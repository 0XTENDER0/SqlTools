using SqlTools.Detection;
using SqlTools.Parsing;
using SqlTools.Schema;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SqlTools.Tests
{
    /// <summary>F1 (where is this table/column used) and F2 (schema drift): extraction, query, index on real files, diff, report.</summary>
    internal static class UsageTests
    {
        private static StringUsage Extract(string sql)
        {
            var model = SqlModelBuilder.Build(sql, SqlLexer.Tokenize(sql, false), false);
            return SqlUsageExtractor.Extract(model);
        }

        private static ColumnUse Col(StringUsage u, string name, int nth = 0) =>
            u.Columns.Where(c => string.Equals(c.Column, name, StringComparison.OrdinalIgnoreCase)).Skip(nth).FirstOrDefault();

        private static SqlStringEntry Entry(string file, string sql)
        {
            var u = Extract(sql);
            return new SqlStringEntry
            {
                File = file, Line = 1, Col = 1, Preview = sql,
                Tables = u.Tables.ToArray(), TablePos = u.Tables.Select(t => new FilePos(1, t.Start + 1)).ToArray(),
                Columns = u.Columns.ToArray(), ColumnPos = u.Columns.Select(c => new FilePos(1, c.Start + 1)).ToArray()
            };
        }

        public static void Run()
        {
            ExtractionTests();
            QueryTests();
            TargetTests();
            IndexTests();
            DiffTests();
        }

        // ------------------------------------------------------------------------------------------------
        private static void ExtractionTests()
        {
            var u = Extract("SELECT u.Name, o.Total FROM Users u JOIN Orders o ON o.UserId = u.Id WHERE u.Id = 1");
            T.Eq(2, u.Tables.Count, "usage: two tables");
            T.Check(u.Tables.Any(t => t.Name.Name == "Users") && u.Tables.Any(t => t.Name.Name == "Orders"), "usage: table names");
            T.Eq("Users", Col(u, "Name")?.Table?.Name, "usage: alias u.Name -> Users");
            T.Eq("Orders", Col(u, "Total")?.Table?.Name, "usage: alias o.Total -> Orders");
            T.Eq("Orders", Col(u, "UserId")?.Table?.Name, "usage: o.UserId in ON -> Orders");
            T.Eq(2, u.Columns.Count(c => c.Column == "Id" && c.Table?.Name == "Users"), "usage: u.Id counted twice");

            u = Extract("SELECT Name FROM Users");
            var bare = Col(u, "Name");
            T.Check(bare != null && bare.Table == null && bare.Exclusive && bare.Candidates.Length == 1 && bare.Candidates[0].Name == "Users", "usage: bare column of a single table is exclusive");

            u = Extract("SELECT Name, Email FROM Users u JOIN Products p ON p.Id = u.Id");
            bare = Col(u, "Name");
            T.Check(bare != null && !bare.Exclusive && bare.Candidates.Length == 2, "usage: bare column with two tables lists both");

            u = Extract("SELECT COUNT(*), GETDATE(), Name AS N FROM Users ORDER BY N");
            T.Eq(1, u.Columns.Count, "usage: functions, keywords and aliases are not columns");
            T.Eq("Name", u.Columns[0].Column, "usage: the real column is found");

            u = Extract("WITH x AS (SELECT Id, Name FROM Users) SELECT x.Id FROM x");
            T.Eq(1, u.Tables.Count, "usage: CTE is not a table");
            T.Eq("Users", u.Tables[0].Name.Name, "usage: the table behind the CTE is");
            T.Check(Col(u, "Id")?.Candidates.Length == 1 && Col(u, "Id").Exclusive, "usage: bare column inside a CTE body belongs to its table");
            T.Check(u.Columns.All(c => c.Table == null || c.Table.Name != "x"), "usage: x.Id is not attributed to a table");

            u = Extract("SELECT d.Name FROM (SELECT Name FROM Users) d");
            T.Eq(1, u.Tables.Count, "usage: derived table is not a table");
            T.Check(u.Columns.All(c => c.Table == null || c.Table.Name != "d"), "usage: d.Name is not attributed to a table");

            u = Extract("UPDATE u SET Name = 'x' FROM Users u WHERE u.Id = 1");
            T.Eq(1, u.Tables.Count, "usage: UPDATE alias is not a second table");

            u = Extract("INSERT INTO Users (Name, Email) VALUES ('a', 'b')");
            T.Check(Col(u, "Email")?.Candidates.Length == 1 && Col(u, "Email").Candidates[0].Name == "Users", "usage: INSERT column list belongs to the target");

            u = Extract("SELECT * FROM Archive.dbo.Orders o WHERE o.Total > 1");
            T.Eq("Archive", u.Tables[0].Name.Database, "usage: database part kept");
            T.Eq("dbo", u.Tables[0].Name.Schema, "usage: schema part kept");
            T.Eq("Archive", Col(u, "Total")?.Table?.Database, "usage: alias keeps the database");

            u = Extract("SELECT * FROM #tmp t JOIN sys.objects o ON o.name = t.name");
            T.Eq(0, u.Tables.Count, "usage: temp tables and sys views are not counted");
        }

        // ------------------------------------------------------------------------------------------------
        private static void QueryTests()
        {
            var schema = T.Schema();
            var entries = new List<SqlStringEntry>
            {
                Entry("a.cs", "SELECT u.Email FROM Users u"),
                Entry("b.cs", "SELECT Email FROM Users"),
                Entry("c.cs", "SELECT Email FROM Users u JOIN Products p ON p.Id = u.Id"),
                Entry("d.cs", "SELECT Name FROM Users u JOIN Products p ON p.Id = u.Id"),
                Entry("e.cs", "SELECT p.Email FROM Products p"),
                Entry("f.cs", "SELECT Id FROM Orders")
            };
            var users = new TableName { Name = "Users" };

            var m = SqlUsageQuery.Find(entries, schema, users, "Email");
            T.Eq(3, m.Count, "query: Users.Email in a, b, c");
            T.Check(m.All(x => x.Entry.File != "e.cs"), "query: p.Email is another table");
            T.Check(m.First(x => x.Entry.File == "a.cs").Certain, "query: alias is certain");
            T.Check(m.First(x => x.Entry.File == "b.cs").Certain, "query: single table bare column is certain");
            T.Check(m.First(x => x.Entry.File == "c.cs").Certain, "query: bare column is certain when the schema says the other table has no such column");

            m = SqlUsageQuery.Find(entries, null, users, "Email");
            T.Check(!m.First(x => x.Entry.File == "c.cs").Certain, "query: without a schema the same bare column is only possible");

            m = SqlUsageQuery.Find(entries, schema, users, "Name");
            T.Check(m.Count == 1 && !m[0].Certain, "query: Name exists in Users and Products -> possible");

            m = SqlUsageQuery.Find(entries, schema, new TableName { Schema = "dbo", Name = "users" }, null);
            T.Eq(4, m.Count, "query: table usage, case-insensitive, with schema");
            m = SqlUsageQuery.Find(entries, schema, new TableName { Schema = "Sales", Name = "Users" }, null);
            T.Eq(0, m.Count, "query: another schema does not match");
            m = SqlUsageQuery.Find(entries, schema, new TableName { Name = "Orders" }, "Id");
            T.Eq(1, m.Count, "query: Orders.Id");
            T.Eq(0, SqlUsageQuery.Find(entries, schema, new TableName { Name = "Nope" }, "Id").Count, "query: unknown table");
        }

        private static void TargetTests()
        {
            var schema = T.Schema();
            TableName t; string c, err;

            T.Check(UsageTarget.TryParse("Users", schema, out t, out c, out err) && t.Name == "Users" && c == null, "target: table");
            T.Check(UsageTarget.TryParse("Users.Email", schema, out t, out c, out err) && t.Name == "Users" && t.Schema == null && c == "Email", "target: table.column");
            T.Check(UsageTarget.TryParse("dbo.Users", schema, out t, out c, out err) && t.Schema == "dbo" && t.Name == "Users" && c == null, "target: schema.table");
            T.Check(UsageTarget.TryParse("Sales.Invoices", schema, out t, out c, out err) && t.Schema == "Sales" && c == null, "target: a non-default schema name is recognised from the schema");
            T.Check(UsageTarget.TryParse("dbo.Users.Email", schema, out t, out c, out err) && t.Schema == "dbo" && t.Name == "Users" && c == "Email", "target: schema.table.column");
            T.Check(UsageTarget.TryParse("[Order Details].[Qty]", null, out t, out c, out err) && t.Name == "Order Details" && c == "Qty", "target: brackets");
            T.Check(UsageTarget.TryParse("dbo.Users", null, out t, out c, out err) && t.Schema == "dbo" && c == null, "target: without a schema dbo is still a schema");
            T.Check(!UsageTarget.TryParse("", schema, out t, out c, out err) && err != null, "target: empty is an error");
            T.Check(!UsageTarget.TryParse("a..b", schema, out t, out c, out err), "target: empty part is an error");

            var withDb = T.Schema();
            withDb.Databases.Add(new DbSchema { Database = "Archive", Tables = { new DbTable { Schema = "dbo", Name = "Orders" } } });
            T.Check(UsageTarget.TryParse("Archive.dbo.Orders", withDb, out t, out c, out err) && t.Database == "Archive" && t.Name == "Orders" && c == null, "target: database.schema.table");
        }

        // ------------------------------------------------------------------------------------------------
        private static void IndexTests()
        {
            string dir = Path.Combine(Path.GetTempPath(), "SqlToolsUsage-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            Directory.CreateDirectory(Path.Combine(dir, "bin"));
            try
            {
                string repo = Path.Combine(dir, "Repo.cs");
                File.WriteAllText(repo, string.Join("\n",
                    "class Repo",
                    "{",
                    "    string a = \"SELECT u.Email, u.Name FROM Users u WHERE u.Id = @id\";",
                    "    string b = \"SELECT Email FROM Users\";",
                    "    string sqlOrders = \"SELECT Total FROM Orders WHERE UserId = 1\";",
                    "    string notSql = \"hello world, this is just text\";",
                    "}",
                    ""));
                File.WriteAllText(Path.Combine(dir, "sub", "Other.cs"), "class Other { string q = @\"SELECT Email\n  FROM dbo.Users\n WHERE Id = 2\"; }");
                File.WriteAllText(Path.Combine(dir, "bin", "Skipped.cs"), "class S { string q = \"SELECT Email FROM Users\"; }");

                var settings = new DetectionSettings();
                var aliases = new Dictionary<string, string>();
                var first = SqlUsageIndex.Build(dir, settings, aliases, 1, null, CancellationToken.None);

                T.Eq(2, first.FilesScanned, "index: bin is skipped");
                T.Eq(2, first.FilesParsed, "index: both files parsed");
                T.Eq(4, first.Entries.Count, "index: four SQL strings (the plain text is not one)");

                var users = new TableName { Name = "Users" };
                var emails = SqlUsageQuery.Find(first.Entries, T.Schema(), users, "Email");
                T.Eq(3, emails.Count, "index: Users.Email used three times");

                var inRepo = emails.Where(x => x.Entry.File == repo).OrderBy(x => x.Line).ToList();
                T.Eq(3, inRepo[0].Line, "index: line of u.Email (1-based)");
                T.Eq(26, inRepo[0].Col, "index: column of the Email token (1-based)");
                T.Eq(4, inRepo[1].Line, "index: line of the second string");
                var multi = emails.First(x => x.Entry.File != repo);
                T.Eq(1, multi.Line, "index: multi-line string, the column is on its first line");

                var tableUses = SqlUsageQuery.Find(first.Entries, null, new TableName { Schema = "dbo", Name = "Users" }, null);
                T.Eq(3, tableUses.Count, "index: table usages (alias, bare, schema-qualified)");
                var other = tableUses.First(x => x.Entry.File != repo);
                T.Eq(2, other.Line, "index: table name found on the second line of a verbatim string");

                // a second build reuses unchanged files
                var second = SqlUsageIndex.Build(dir, settings, aliases, 1, first, CancellationToken.None);
                T.Eq(0, second.FilesParsed, "index: nothing re-read when nothing changed");
                T.Eq(4, second.Entries.Count, "index: same entries after reuse");

                File.WriteAllText(repo, "class Repo { string b = \"SELECT Id FROM Orders\"; }");
                File.SetLastWriteTimeUtc(repo, DateTime.UtcNow.AddMinutes(5));
                var third = SqlUsageIndex.Build(dir, settings, aliases, 1, second, CancellationToken.None);
                T.Eq(1, third.FilesParsed, "index: only the changed file is re-read");
                T.Eq(2, third.Entries.Count, "index: entries follow the file change");

                File.WriteAllText(Path.Combine(dir, "Broken.cs"), "class { \"SELECT * FROM Users");
                var broken = SqlUsageIndex.Build(dir, settings, aliases, 1, third, CancellationToken.None);
                T.Check(broken.FilesFailed == 0 && broken.Entries.Count >= 2, "index: a file with syntax errors does not stop the scan");

                // F2 end to end on these files
                var baseline = T.Schema();
                var current = T.Schema();
                current.Tables.First(t => t.Name == "Users").Columns.RemoveAll(c => c.Name == "Email");
                current.BuildIndex();
                var changes = SchemaDiff.Compute(baseline, current);
                string report = DriftReport.Format("baseline", "live", baseline, changes, first.Entries, first.FilesScanned, false);
                T.Check(report.Contains("BREAKING"), "report: has a breaking section");
                T.Check(report.Contains("dbo.Users.Email") && report.Contains("was removed"), "report: names the removed column");
                T.Check(report.Contains(repo + "(3,26)"), "report: clickable file(line,col) of a use");
                T.Check(report.Contains("3 SQL strings"), "report: counts the affected strings", report);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
        }

        // ------------------------------------------------------------------------------------------------
        private static void DiffTests()
        {
            var baseline = T.Schema();
            T.Eq(0, SchemaDiff.Compute(baseline, T.Schema()).Count, "diff: same schema, no changes");

            var current = T.Schema();
            var users = current.Tables.First(t => t.Name == "Users");
            users.Columns.RemoveAll(c => c.Name == "Email");
            users.Columns.Add(new DbColumn { Name = "EmailAddress", Type = "nvarchar(100)", Nullable = true });
            users.Columns.First(c => c.Name == "Name").Type = "nvarchar(20)";                 // shorter: not breaking
            users.Columns.First(c => c.Name == "CreatedAt").Nullable = false;
            var orders = current.Tables.First(t => t.Name == "Orders");
            orders.Columns.First(c => c.Name == "Total").Type = "nvarchar(20)";               // number -> text: breaking
            current.Tables.RemoveAll(t => t.Name == "Products");
            current.Tables.Add(new DbTable { Schema = "dbo", Name = "Audit", Columns = { new DbColumn { Name = "Id", Type = "int" } } });
            current.Procedures.Clear();
            current.Procedures.Add(new DbRoutine { Schema = "dbo", Name = "usp_New" });
            current.BuildIndex();

            var changes = SchemaDiff.Compute(baseline, current);
            SchemaChange Find(ChangeKind k, string table = null, string column = null) =>
                changes.FirstOrDefault(c => c.Kind == k && (table == null || c.Table?.Name == table) && (column == null || c.Column == column));

            var removed = Find(ChangeKind.ColumnRemoved, "Users", "Email");
            T.Check(removed != null && removed.Breaking && removed.Description.Contains("renamed to 'EmailAddress'"), "diff: removed column, rename hint", removed?.Description);
            T.Check(Find(ChangeKind.ColumnAdded, "Users", "EmailAddress") is { Breaking: false }, "diff: added column is not breaking");
            var shorter = Find(ChangeKind.ColumnTypeChanged, "Users", "Name");
            T.Check(shorter != null && !shorter.Breaking, "diff: same type, shorter length is not breaking");
            var kind = Find(ChangeKind.ColumnTypeChanged, "Orders", "Total");
            T.Check(kind != null && kind.Breaking && kind.HasUsages, "diff: decimal -> nvarchar is breaking");
            T.Check(Find(ChangeKind.ColumnNullabilityChanged, "Users", "CreatedAt") is { Breaking: false }, "diff: nullability change listed");
            var gone = Find(ChangeKind.TableRemoved, "Products");
            T.Check(gone != null && gone.Breaking && gone.HasUsages, "diff: removed table is breaking");
            T.Check(Find(ChangeKind.TableAdded, "Audit") != null, "diff: added table");
            T.Check(Find(ChangeKind.ProcedureRemoved) is { Breaking: true } && Find(ChangeKind.ProcedureAdded) != null, "diff: procedures");
            T.Check(changes.TakeWhile(c => c.Breaking).Count() == changes.Count(c => c.Breaking), "diff: breaking changes come first");

            // table rename hint: same columns under another name
            var renamed = T.Schema();
            renamed.Tables.First(t => t.Name == "Products").Name = "Articles";
            renamed.BuildIndex();
            var rename = SchemaDiff.Compute(baseline, renamed).First(c => c.Kind == ChangeKind.TableRemoved);
            T.Check(rename.Description.Contains("renamed to 'dbo.Articles'"), "diff: table rename hint", rename.Description);

            // other databases
            var oldDb = T.Schema();
            oldDb.Databases.Add(new DbSchema { Database = "Archive", Tables = { new DbTable { Schema = "dbo", Name = "Orders", Columns = { new DbColumn { Name = "Id", Type = "int" }, new DbColumn { Name = "Old", Type = "int" } } } } });
            var newDb = T.Schema();
            newDb.Databases.Add(new DbSchema { Database = "Archive", Tables = { new DbTable { Schema = "dbo", Name = "Orders", Columns = { new DbColumn { Name = "Id", Type = "int" } } } } });
            var other = SchemaDiff.Compute(oldDb, newDb);
            T.Check(other.Count == 1 && other[0].Database == "Archive" && other[0].Table.Database == "Archive" && other[0].Column == "Old", "diff: change inside another database");
            var lost = SchemaDiff.Compute(oldDb, T.Schema());
            T.Check(lost.Any(c => c.Kind == ChangeKind.DatabaseRemoved), "diff: a database that is gone is reported");

            // report with usages: Orders.Total type change finds the string that uses it
            var entries = new List<SqlStringEntry> { Entry("x.cs", "SELECT Total FROM Orders"), Entry("y.cs", "SELECT Id FROM Users") };
            string report = DriftReport.Format("old", "new", baseline, changes, entries, 2, false);
            T.Check(report.Contains("x.cs(1,"), "report: type change lists the string using the column");
            T.Check(!report.Contains("y.cs(1,"), "report: unrelated strings are not listed");
            T.Check(report.Contains("OTHER CHANGES"), "report: non-breaking changes are listed");
            T.Check(DriftReport.Format("a", "b", baseline, new List<SchemaChange>(), entries, 2, false).Contains("No differences"), "report: no changes message");
        }
    }
}
