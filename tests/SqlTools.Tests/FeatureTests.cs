using Microsoft.CodeAnalysis.CSharp;
using SqlTools.Detection;
using SqlTools.Parsing;
using SqlTools.Schema;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlTools.Tests
{
    /// <summary>Tests for: value (hole) checks, derived tables and CTEs, unqualified columns, several databases, table aliases.</summary>
    internal static class FeatureTests
    {
        public static void Run()
        {
            HoleCaptureTests();
            HoleCheckTests();
            DerivedTableTests();
            UnqualifiedColumnTests();
            MultiDatabaseTests();
            AliasTests();
            FixTests();
            ResultMappingTests();
            RealWorldTests();
            SyntaxTests();
            ClassEditorTests();
        }

        // ------------------------------------------------------------------------------------------------
        private static SqlRegion FirstRegion(string code) =>
            SqlRegionFinder.Find(CSharpSyntaxTree.ParseText(code).GetRoot(), new DetectionSettings()).OrderBy(r => r.BufferStart).First();

        private static SqlModel ModelOf(SqlRegion r, IReadOnlyDictionary<string, string> aliases = null) =>
            SqlModelBuilder.Build(r.Text.Text, r.Tokens, r.Text.RawQuotes, r.Text.Holes, aliases);

        private static List<SqlDiagnostic> HoleDiagnose(string code, DbSchema schema = null, HoleCheckSettings settings = null)
        {
            var r = FirstRegion(code);
            return SqlHoleChecks.Check(ModelOf(r), schema ?? T.Schema(), settings ?? HoleCheckSettings.Parse(null, null));
        }

        private static HoleCheckSettings Defaults() => HoleCheckSettings.Parse(null, null);

        // ------------------------------------------------------------------------------------------------
        private static void HoleCaptureTests()
        {
            var r = FirstRegion("""class C { void M(){ var sql = $"SELECT * FROM {Globals.databasename}.dbo.T WHERE a = {mn.sql_num(id)} AND b = {(x ? "1" : "2")}"; } }""");
            T.Eq(3, r.Text.Holes.Length, "holes: three interpolations captured");
            T.Eq("Globals.databasename", r.Text.Holes[0].Expression, "holes: member chain text");
            T.Eq(HoleShape.Name, r.Text.Holes[0].Shape, "holes: member chain is a Name");
            T.Eq(HoleShape.Invocation, r.Text.Holes[1].Shape, "holes: call is an Invocation");
            T.Eq("mn.sql_num", r.Text.Holes[1].Callee, "holes: callee text");
            T.Eq(HoleShape.SafeLiteral, r.Text.Holes[2].Shape, "holes: ternary of literals is safe");
            T.Eq(r.Text.Text.IndexOf(SqlLexer.Hole), r.Text.Holes[0].Offset, "holes: offset points at the placeholder");

            string code = "class C { void M(){ var sql = $\"SELECT {mn.sql_num(id)}\"; } }";
            r = FirstRegion(code);
            var h = r.Text.Holes[0];
            T.Eq("mn.sql_num(id)", code.Substring(h.BufferStart, h.BufferLength), "holes: buffer range covers the expression");
            T.Eq("mn.sql_num", code.Substring(h.CalleeStart, h.CalleeLength), "holes: callee range");

            r = FirstRegion("class C { void M(){ var sql = \"SELECT * FROM T WHERE a = \" + x + y; } }");
            T.Eq(1, r.Text.Holes.Length, "holes: adjacent operands share one placeholder");
            T.Eq(2, r.Text.Holes[0].Count, "holes: ... and say so");
        }

        // ------------------------------------------------------------------------------------------------
        private static void HoleCheckTests()
        {
            var d = HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Id = {id}"; } }""");
            T.Eq(1, d.Count, "value: unwrapped value flagged");
            T.Check(d.Count == 1 && d[0].Message.Contains("as-is"), "value: unwrapped message", d.Count > 0 ? d[0].Message : "");
            T.Check(d.Count == 1 && d[0].BufferStart >= 0 && d[0].BufferLength == 2, "value: diagnostic points at the C# expression");
            T.Check(d.Count == 1 && d[0].Fixes.Count >= 2 && d[0].Fixes[0].Text == "mn.sql_num(id)" && d[0].Fixes[0].InBuffer,
                    "value: fix list starts with the wrapper that fits an int column", d.Count > 0 ? string.Join("|", d[0].Fixes.Select(f => f.Text)) : "");
            d = HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Users WHERE Name = {name}"; } }""");
            T.Check(d.Count == 1 && d[0].Fixes[0].Text == "mn.sql_str(name)", "value: text column prefers sql_str");

            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Id = {mn.sql_num(id)}"; } }""").Count, "value: wrapped correctly is fine");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Users WHERE Name = {mn.sql_str(name)}"; } }""").Count, "value: sql_str on text is fine");

            d = HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Id = {mn.sql_str(id)}"; } }""");
            T.Eq(1, d.Count, "type: text wrapper on an int column");
            T.Check(d.Count == 1 && d[0].Message.Contains("Orders.Id") && d[0].Message.Contains("int"), "type: message names the column", d.Count > 0 ? d[0].Message : "");
            T.Check(d.Count == 1 && d[0].Fixes.Count == 1 && d[0].Fixes[0].Text == "mn.sql_num" && d[0].Fixes[0].Length == "mn.sql_str".Length, "type: fix swaps the callee only");

            d = HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Users WHERE Name = {mn.sql_num(x)}"; } }""");
            T.Eq(1, d.Count, "type: number wrapper on a text column");
            d = HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Users u WHERE u.Name LIKE {mn.sql_num(x)}"; } }""");
            T.Eq(1, d.Count, "type: LIKE with a qualified column");
            d = HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE {mn.sql_str(x)} = Id"; } }""");
            T.Eq(1, d.Count, "type: value on the left side");
            d = HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Id IN ({mn.sql_str(x)})"; } }""");
            T.Eq(1, d.Count, "type: single-value IN list");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Users WHERE CreatedAt > {mn.sql_str(x)}"; } }""").Count, "type: text for a date column is accepted");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Id = {mn.sql_str(id)}"; } }""", null, new HoleCheckSettings { CheckTypes = false, Wrappers = Defaults().Wrappers }).Count, "type: can be switched off");

            d = HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Users WHERE Name = '{mn.sql_str(name)}'"; } }""");
            T.Check(d.Count == 1 && d[0].Message.Contains("twice"), "quotes: wrapper inside quotes is a double quote", d.Count > 0 ? d[0].Message : "none");
            d = HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Users WHERE Name = '{name}'"; } }""");
            T.Check(d.Count == 1 && d[0].Message.Contains("without escaping"), "quotes: raw value inside quotes", d.Count > 0 ? d[0].Message : "none");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Users WHERE Name = '{(a ? "x" : "y")}'"; } }""").Count, "quotes: ternary of literals is safe");

            // positions that are never judged
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM {Globals.databasename}.dbo.Users"; } }""").Count, "never: database qualifier");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM {table} WHERE 1 = 1"; } }""").Count, "never: table name");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM dbo.{table}"; } }""").Count, "never: table after schema");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Users_{suffix}"; } }""").Count, "never: part of a name");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT {cols} FROM Users ORDER BY {sort}"; } }""").Count, "never: select list / order by");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT ISNULL(Name, {x}) FROM Users"; } }""").Count, "never: function arguments are ambiguous");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Id = {5}"; } }""").Count, "never: numeric literal");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Status = {Globals.databasename}"; } }""").Count, "safe expressions are configurable");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Id = {id}"; } }""", null, HoleCheckSettings.Parse(null, "id")).Count, "safe expression list is honoured");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Id = {a}{b}"; } }""").Count, "never: merged holes");

            // other value positions
            T.Eq(1, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Id IN ({string.Join(",", ids)})"; } }""").Count, "value: IN (...) with a call that is not a wrapper");
            T.Eq(1, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Total BETWEEN {a} AND {b}"; } }""").Count == 2 ? 1 : 0, "value: both ends of BETWEEN");
            T.Eq(1, HoleDiagnose("""class C { void M(){ var sql = $"UPDATE Users SET Name = {name} WHERE Id = 1"; } }""").Count, "value: UPDATE SET");

            // INSERT ... VALUES maps values to the column list
            d = HoleDiagnose("""class C { void M(){ var sql = $"INSERT INTO Orders (UserId, Total) VALUES ({mn.sql_str(a)}, {mn.sql_num(b)})"; } }""");
            T.Check(d.Count == 1 && d[0].Message.Contains("Orders.UserId"), "insert: first value checked against first column", d.Count > 0 ? d[0].Message : "none");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"INSERT INTO Orders (UserId, Total) VALUES ({mn.sql_num(a)}, {mn.sql_num(b)})"; } }""").Count, "insert: correct wrappers are fine");
            T.Eq(1, HoleDiagnose("""class C { void M(){ var sql = $"INSERT INTO Orders (UserId, Total) VALUES ({mn.sql_num(a)}, {mn.sql_num(b)}), ({mn.sql_num(c)}, {mn.sql_str(d)})"; } }""").Count, "insert: second row is mapped too");

            // settings
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Id = {id}"; } }""", null, new HoleCheckSettings { Enabled = false }).Count, "settings: disabled");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Id = {id}"; } }""", null, new HoleCheckSettings { WarnUnwrapped = false, Wrappers = Defaults().Wrappers }).Count, "settings: unwrapped warning off");
            var custom = HoleCheckSettings.Parse("Sql.Q=text; Sql.N=number; Sql.D=date", "");
            T.Eq(3, custom.Wrappers.Count, "settings: wrapper list parses");
            T.Eq(ValueKind.Date, custom.FindWrapper("Whatever.D").Kind, "settings: wrapper kind by short name");
            T.Eq(0, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Id = {Sql.N(id)}"; } }""", null, custom).Count, "settings: custom wrapper accepted");
            T.Eq(1, HoleDiagnose("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Id = {Sql.Q(id)}"; } }""", null, custom).Count, "settings: custom wrapper type-checked");

            // without a schema the type check has nothing to compare, but unwrapped values are still found
            T.Eq(1, SqlHoleChecks.Check(ModelOf(FirstRegion("""class C { void M(){ var sql = $"SELECT * FROM Orders WHERE Id = {id}"; } }""")), null, Defaults()).Count, "value: works without a schema");
        }

        // ------------------------------------------------------------------------------------------------
        private static void DerivedTableTests()
        {
            var r = T.Complete("SELECT d.| FROM (SELECT 1 a) d");
            T.Check(r != null && r.Items.Count == 1 && T.Has(r, "a"), "derived: expression with implicit alias");

            r = T.Complete("SELECT o.| FROM Users u LEFT JOIN (SELECT * FROM Orders) o ON 1 = 1");
            T.Check(r != null && r.Items.Count == 4 && T.Has(r, "Total"), "derived: SELECT * takes the table's columns");

            r = T.Complete("SELECT avs.| FROM \u0001.dbo.Users s LEFT JOIN (SELECT * FROM \u0001.dbo.Orders WHERE UserId = 1) avs ON 1 = 1");
            T.Check(r != null && T.Has(r, "Total") && T.Has(r, "UserId"), "derived: through {db}.dbo. (the GetTranslations pattern)");

            r = T.Complete("WITH c AS (SELECT Id, Name AS N FROM Users) SELECT c.| FROM c");
            T.Check(r != null && r.Items.Count == 2 && T.Has(r, "Id") && T.Has(r, "N") && !T.Has(r, "Name"), "cte: columns and aliases of the select list");

            r = T.Complete("WITH c (x, y) AS (SELECT Id, Name FROM Users) SELECT c.| FROM c");
            T.Check(r != null && r.Items.Count == 2 && T.Has(r, "x") && T.Has(r, "y"), "cte: explicit column list");

            r = T.Complete("WITH r AS (SELECT Id FROM Users UNION ALL SELECT r.Id + 1 FROM r) SELECT r.| FROM r");
            T.Check(r != null && T.Has(r, "Id"), "cte: recursive CTE does not loop");

            r = T.Complete("SELECT d.| FROM (SELECT u.* FROM Users u JOIN Orders o ON 1 = 1) d");
            T.Eq(5, r?.Items.Count ?? -1, "derived: u.* expands only that table");

            r = T.Complete("SELECT d.| FROM (SELECT COUNT(*) cnt, Id, Name AS Nm, u.Email FROM Users u GROUP BY Id) d");
            T.Check(r != null && r.Items.Count == 4 && T.Has(r, "cnt") && T.Has(r, "Nm") && T.Has(r, "Email") && T.Has(r, "Id"), "derived: implicit alias, AS, qualified column");

            r = T.Complete("SELECT d.| FROM (SELECT DISTINCT TOP 5 Id FROM Users ORDER BY Id) d");
            T.Check(r != null && T.Has(r, "Id") && r.Items.Count == 1, "derived: DISTINCT / TOP are skipped");

            r = T.Complete("SELECT d.| FROM (SELECT Id FROM Users UNION SELECT Id FROM Orders) d");
            T.Check(r != null && r.Items.Count == 1, "derived: UNION uses the first select");

            r = T.Complete("SELECT d.| FROM (SELECT Id, * FROM #t) d");
            T.Check(r != null && T.Has(r, "Id"), "derived: known columns are still offered when part of the list is unknown");

            T.Check(T.Complete("SELECT d.| FROM (VALUES (1)) d(a)") == null, "derived: VALUES stays unknown");

            // column types survive
            string q = "SELECT d.Id FROM (SELECT Id FROM Users) d";
            var model = SqlModelBuilder.Build(q, SqlLexer.Tokenize(q, false), false);
            var sym = SqlDiagnosticsEngine.Resolve(model, T.Schema(), q.IndexOf("Id") + 1);
            T.Check(sym != null && sym.Column != null && sym.Column.Type == "int" && sym.Table.Synthetic && sym.Table.SyntheticKind == "derived table", "derived: hover shows the real column type");

            // diagnostics
            var d = T.Diagnose("SELECT d.Nmae FROM (SELECT Id, Name FROM Users) d");
            T.Check(d.Count == 1 && d[0].Message.Contains("Did you mean 'Name'"), "derived: typo on a derived column", d.Count > 0 ? d[0].Message : "none");
            T.Eq(1, T.Diagnose("SELECT d.Zzz FROM (SELECT * FROM Users) d").Count, "derived: unknown column over SELECT *");
            T.Eq(0, T.Diagnose("SELECT d.Zzz FROM (SELECT * FROM #t) d").Count, "derived: unknown source means no judgement");
            T.Eq(0, T.Diagnose("SELECT d.Zzz FROM (SELECT Id, * FROM Users u JOIN #t t ON 1 = 1) d").Count, "derived: partial column list never flags");
            T.Eq(0, T.Diagnose("SELECT c.Id, c.N FROM (SELECT Id, Name N FROM Users) c").Count, "derived: all names resolve");
            T.Eq(1, T.Diagnose("WITH c AS (SELECT Id FROM Users) SELECT c.Nope FROM c").Count, "cte: unknown column");
            T.Eq(0, T.Diagnose("WITH c (x) AS (SELECT Id FROM Users) SELECT c.x FROM c").Count, "cte: explicit column list resolves");
        }

        // ------------------------------------------------------------------------------------------------
        private static void UnqualifiedColumnTests()
        {
            var d = T.Diagnose("SELECT Nmae FROM Users");
            T.Check(d.Count == 1 && d[0].Message.Contains("Did you mean 'Name'") && d[0].Fixes.Count == 1 && d[0].Fixes[0].Text == "Name", "bare: typo flagged with a fix", d.Count > 0 ? d[0].Message : "none");
            d = T.Diagnose("SELECT Name FROM Users WHERE Emial = 'x'");
            T.Check(d.Count == 1 && d[0].Message.Contains("'Emial'"), "bare: typo in WHERE");

            string[] clean =
            {
                "SELECT Name FROM Users",
                "SELECT Name AS Nm FROM Users ORDER BY Nm",
                "SELECT Name Nm FROM Users ORDER BY Nm",
                "SELECT COUNT(*) cnt FROM Users GROUP BY Name HAVING COUNT(*) > 1 ORDER BY cnt",
                "SELECT u.Id FROM Users u JOIN Orders o ON u.Id = o.UserId WHERE Total > 5",
                "SELECT Zzz FROM #t",
                "SELECT Zzz FROM Users u, STRING_SPLIT('a', ',') s",
                "SELECT Zzz FROM Users u JOIN (SELECT * FROM #t) d ON 1 = 1",
                "SELECT DATEPART(hour, CreatedAt), DATEDIFF(day, CreatedAt, GETDATE()) FROM Users",
                "SELECT * FROM Users WITH (NOLOCK) WHERE Name = 'x'",
                "SELECT * FROM Users u WITH (INDEX(ix_users)) WHERE u.Id = 1",
                "SELECT * FROM Users OPTION (RECOMPILE, MAXDOP 1)",
                "SELECT * FROM Users u WHERE EXISTS (SELECT 1 FROM Orders o WHERE o.UserId = Id)",
                "SELECT u FROM Users u",
                "SELECT x = Id FROM Users WHERE 1 = 1 ORDER BY x",
                "SELECT Name COLLATE Latin1_General_CI_AS FROM Users",
                "SELECT CAST(Id AS varchar(10)) FROM Users",
                "SELECT CASE WHEN Id = 1 THEN 'a' ELSE 'b' END FROM Users",
                "SELECT Id, ROW_NUMBER() OVER (PARTITION BY Name ORDER BY Id ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) FROM Users",
                "SELECT Name FROM Users FOR JSON AUTO",
                "SELECT * FROM (SELECT Id FROM Users) d WHERE Id = 1",
                "WITH c AS (SELECT Id AS Ident FROM Users) SELECT Ident FROM c",
                "WITH c (a) AS (SELECT Id FROM Users) SELECT a FROM c",
                "SELECT * FROM Users PIVOT (COUNT(Id) FOR Name IN ([a], [b])) p",
                "ALTER TABLE Users ADD Foo int",
                "DECLARE @x int; SET @x = 1",
                "EXEC usp_Whatever @a = 1",
                "SELECT {0} FROM Users",
                "SELECT Col_\u0001 FROM Users",
                "SELECT \u0001 FROM Users WHERE \u0001 = 1",
                "INSERT INTO Users (Name, Email) VALUES ('a', 'b')",
                "UPDATE Users SET Name = 'x' WHERE Id = 1",
                "DELETE u FROM Users u WHERE u.Id = 1",
                "SELECT * INTO NewT FROM Users",
                "MERGE Users AS t USING Orders AS s ON t.Id = s.UserId WHEN MATCHED THEN UPDATE SET Name = 'x'"
            };
            foreach (var sql in clean)
            {
                var dd = T.Diagnose(sql);
                T.Check(dd.Count == 0, "bare: no false positive for: " + sql.Replace("\u0001", "{}"), dd.Count > 0 ? dd[0].Message : "");
            }

            T.Eq(1, T.Diagnose("SELECT Zzz FROM \u0001.dbo.Users").Count, "bare: through {db}.dbo.");
            T.Eq(1, T.Diagnose("SELECT * FROM Users WHERE Id IN (SELECT Qqq FROM Orders)").Count, "bare: in a subquery");
            T.Eq(1, T.Diagnose("INSERT INTO Users (Nme) VALUES ('a')").Count, "bare: INSERT column list");
            var amb = T.Diagnose("SELECT Id FROM Users u JOIN Orders o ON u.Id = o.UserId");
            T.Check(amb.Count == 1 && amb[0].Fixes.Count == 2, "ambiguous: Id exists in both tables");
            T.Eq(0, T.Diagnose("SELECT Name FROM Users u JOIN Orders o ON u.Id = o.UserId").Count, "ambiguous: unique column is fine");
            T.Eq(0, T.Diagnose("SELECT Id FROM Users u WHERE EXISTS (SELECT 1 FROM Orders o WHERE o.UserId = u.Id)").Count, "ambiguous: inner scope only");
            T.Eq(0, T.Diagnose("UPDATE u SET Name = 'x' FROM Users u JOIN Products p ON 1 = 1").Count, "ambiguous: not judged for UPDATE");
            var model = SqlModelBuilder.Build("SELECT Nmae FROM Users", SqlLexer.Tokenize("SELECT Nmae FROM Users", false), false);
            T.Eq(0, SqlDiagnosticsEngine.Check(model, T.Schema(), new DiagnosticOptions { CheckUnqualifiedColumns = false }).Count, "bare: can be switched off");
        }

        // ------------------------------------------------------------------------------------------------
        private static DbSchema TwoDatabases()
        {
            var s = T.Schema();
            s.Database = "ERP";
            var archive = new DbSchema { Database = "Archive" };
            var old = new DbTable { Schema = "dbo", Name = "OldOrders" };
            old.Columns.Add(new DbColumn { Name = "Id", Type = "int", Pk = true });
            old.Columns.Add(new DbColumn { Name = "Note", Type = "nvarchar(50)", Nullable = true });
            archive.Tables.Add(old);
            archive.Tables.Add(new DbTable { Schema = "hist", Name = "Snapshots", Columns = { new DbColumn { Name = "Taken", Type = "datetime" } } });
            archive.BuildIndex();
            s.Databases.Add(archive);
            s.BuildIndex();
            return s;
        }

        private static SqlCompletionResult CompleteWith(string withCaret, DbSchema schema, string expression = null, string database = null)
        {
            var (text, caret) = T.Caret(withCaret);
            var tokens = SqlLexer.Tokenize(text, false);
            var holes = new List<SqlHole>();
            if (expression != null) holes.Add(new SqlHole { Offset = text.IndexOf(SqlLexer.Hole), Expression = expression });
            var aliases = database == null ? null : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { SqlModel.NormalizeExpression(expression), database } };
            var settings = new SqlCompletionSettings();
            var ctx = SqlCompletionEngine.Analyze(text, false, tokens, caret, schema, settings, holes, aliases);
            return ctx == null ? null : SqlCompletionEngine.BuildItems(ctx, schema, settings);
        }

        private static void MultiDatabaseTests()
        {
            var s = TwoDatabases();

            var r = T.Complete("SELECT * FROM Archive.dbo.|", s);
            T.Check(T.Has(r, "OldOrders") && !T.Has(r, "Users"), "multidb: tables of the other database");
            r = T.Complete("SELECT * FROM Archive.|", s);
            T.Check(T.Has(r, "dbo") && T.Has(r, "hist") && !T.Has(r, "Sales"), "multidb: schemas of the other database");
            r = T.Complete("SELECT * FROM ERP.|", s);
            T.Check(T.Has(r, "dbo") && T.Has(r, "Sales") && !T.Has(r, "hist"), "multidb: main database by name");
            r = T.Complete("SELECT o.| FROM Archive.dbo.OldOrders o", s);
            T.Check(r != null && r.Items.Count == 2 && T.Has(r, "Note"), "multidb: alias columns from the other database");
            r = T.Complete("SELECT * FROM Archive.dbo.OldOrders.|", s);
            T.Check(T.Has(r, "Note"), "multidb: db.schema.table. lists columns");

            T.Eq(1, T.Diagnose("SELECT * FROM Archive.dbo.OldOrdes", s).Count, "multidb: typo in the other database");
            var d = T.Diagnose("SELECT * FROM Archive.dbo.OldOrdes", s);
            T.Check(d.Count == 1 && d[0].Message.Contains("'OldOrders'"), "multidb: suggestion comes from that database", d.Count > 0 ? d[0].Message : "");
            T.Eq(0, T.Diagnose("SELECT * FROM Archive.dbo.OldOrders", s).Count, "multidb: known table is fine");
            T.Eq(0, T.Diagnose("SELECT * FROM Other.dbo.Whatever", s).Count, "multidb: unknown database stays silent");
            T.Eq(1, T.Diagnose("SELECT o.Nope FROM Archive.dbo.OldOrders o", s).Count, "multidb: unknown column in the other database");
            T.Eq(0, T.Diagnose("SELECT u.Id, o.Note FROM Users u JOIN Archive.dbo.OldOrders o ON o.Id = u.Id", s).Count, "multidb: mixing databases");

            // a configured constant stands for the other database
            r = CompleteWith("SELECT * FROM \u0001.dbo.|", s, "Globals.archiveDb", "Archive");
            T.Check(T.Has(r, "OldOrders") && !T.Has(r, "Users"), "multidb: configured constant -> that database's tables");
            r = CompleteWith("SELECT * FROM \u0001.|", s, "Globals.archiveDb", "Archive");
            T.Check(T.Has(r, "hist"), "multidb: configured constant -> that database's schemas");
            r = CompleteWith("SELECT o.| FROM \u0001.dbo.OldOrders o", s, "Globals.archiveDb", "Archive");
            T.Check(r != null && T.Has(r, "Note"), "multidb: configured constant resolves aliases");
            r = CompleteWith("SELECT * FROM \u0001.dbo.|", s, "Globals.databasename", null);
            T.Check(T.Has(r, "Users") && !T.Has(r, "OldOrders"), "multidb: unconfigured constant is the main database");

            string sql = "SELECT * FROM \u0001.dbo.OldOrdes";
            var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "Globals.archiveDb", "Archive" } };
            var model = SqlModelBuilder.Build(sql, SqlLexer.Tokenize(sql, false), false, new[] { new SqlHole { Offset = sql.IndexOf(SqlLexer.Hole), Expression = "Globals.archiveDb" } }, aliases);
            T.Eq(1, SqlDiagnosticsEngine.Check(model, s).Count, "multidb: configured constant is checked against that database");
            model = SqlModelBuilder.Build(sql, SqlLexer.Tokenize(sql, false), false);
            T.Eq(1, SqlDiagnosticsEngine.Check(model, s).Count, "multidb: without the alias the same text is checked against the main database");

            // the sample file in the repo documents the "databases" list: it must work
            string sample = null;
            for (var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory); dir != null && sample == null; dir = dir.Parent)
                if (System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "sqltools.schema.sample.json"))) sample = System.IO.Path.Combine(dir.FullName, "sqltools.schema.sample.json");
            if (sample != null)
            {
                var fromSample = DbSchema.FromJson(System.IO.File.ReadAllText(sample), sample);
                T.Check(fromSample.MatchesDatabase("ERP") && fromSample.ForDatabase("Archive") != null, "multidb: sample file has a main and an Archive database");
                T.Check(T.Has(T.Complete("SELECT * FROM Archive.dbo.|", fromSample), "OldOrders"), "multidb: sample file's Archive tables complete");
            }
            else T.Check(false, "multidb: sample file not found");

            // json round trip
            var back = DbSchema.FromJson(s.ToJson(), "test");
            T.Eq(1, back.Databases.Count, "multidb: json keeps the other databases");
            T.Check(back.ForDatabase("archive") != null && back.ForDatabase("archive").FindTable("dbo", "OldOrders") != null, "multidb: json schema is indexed");
            T.Check(back.ForDatabase("Nope") == null, "multidb: unknown database -> null");
            T.Check(DbSchema.FromJson("{ \"database\": \"A\", \"tables\": [], \"databases\": [ { \"database\": \"B\", \"tables\": [ { \"schema\": \"dbo\", \"name\": \"X\", \"columns\": [] } ] } ] }", "hand").ForDatabase("B").FindTable("dbo", "X") != null, "multidb: hand-written json");
        }

        // ------------------------------------------------------------------------------------------------
        private static void AliasTests()
        {
            T.Eq("avs", SqlCompletionEngine.SuggestAlias("angebot_verpackung_sprache", null), "alias: snake_case initials");
            T.Eq("oi", SqlCompletionEngine.SuggestAlias("OrderItems", null), "alias: PascalCase initials");
            T.Eq("l", SqlCompletionEngine.SuggestAlias("lieferantenabrechnung", null), "alias: single word");
            T.Eq("od", SqlCompletionEngine.SuggestAlias("Order Details", null), "alias: spaces");
            T.Eq("on2", SqlCompletionEngine.SuggestAlias("OrderName", null), "alias: never a keyword");
            T.Eq("u2", SqlCompletionEngine.SuggestAlias("Users", new HashSet<string> { "u" }), "alias: unique among taken");
            T.Eq("t", SqlCompletionEngine.SuggestAlias("___", null), "alias: nothing usable");

            var r = T.Complete("SELECT * FROM |");
            T.Check(T.Has(r, "Users") && T.Has(r, "Users u") && T.Has(r, "OrderItems oi"), "alias: offered after FROM");
            T.Check(r.Items.First(i => i.Insert == "Users u").Rank > r.Items.First(i => i.Insert == "Users").Rank, "alias: ranked below the plain table");
            r = T.Complete("SELECT * FROM Users u JOIN |");
            T.Check(T.Has(r, "Users u2") && T.Has(r, "Orders o") && !T.Has(r, "Users u"), "alias: unique within the query");
            r = T.Complete("SELECT * FROM \u0001.dbo.|");
            T.Check(T.Has(r, "Users u") && T.Has(r, "Users"), "alias: after {db}.dbo.");
            r = T.Complete("SELECT * FROM Users u, dbo.|");
            T.Check(T.Has(r, "Orders o") && T.Has(r, "Users u2"), "alias: after a comma in the FROM list");
            r = T.Complete("UPDATE |");
            T.Check(T.Has(r, "Users") && !T.Has(r, "Users u"), "alias: not for UPDATE");
            r = T.Complete("INSERT INTO |");
            T.Check(T.Has(r, "Users") && !T.Has(r, "Users u"), "alias: not for INSERT INTO");
            r = T.Complete("SELECT * FROM |", null, new SqlCompletionSettings { SuggestTableAliases = false });
            T.Check(T.Has(r, "Users") && !T.Has(r, "Users u"), "alias: can be switched off");
            r = T.Complete("SELECT * FROM [Us|");
            T.Check(!T.Has(r, "Users u]"), "alias: not inside brackets");
            r = T.Complete("SELECT * FROM Sales.|");
            T.Check(T.Has(r, "Invoices") && T.Has(r, "Invoices i") && !T.Has(r, "Users"), "alias: schema dot");
            r = T.Complete("WITH recent AS (SELECT 1 x) SELECT * FROM |");
            T.Check(T.Has(r, "recent") && !T.Has(r, "recent r"), "alias: CTE names are plain");
            T.Check(T.Has(r, "Users u"), "alias: tables still get one next to a CTE");
        }

        // ------------------------------------------------------------------------------------------------
        private static void FixTests()
        {
            var d = T.Diagnose("SELECT * FROM [Usres]");
            T.Check(d.Count == 1 && d[0].Fixes.Count == 1 && d[0].Fixes[0].Text == "[Users]", "fix: brackets are kept");
            d = T.Diagnose("SELECT * FROM Usres");
            T.Check(d.Count == 1 && d[0].Fixes.Count == 1 && d[0].Fixes[0].Text == "Users" && d[0].Fixes[0].Title == "Change to 'Users'", "fix: plain rename");
            string sql = "SELECT * FROM Usres";
            T.Eq("SELECT * FROM Users", sql.Remove(d[0].Fixes[0].Start, d[0].Fixes[0].Length).Insert(d[0].Fixes[0].Start, d[0].Fixes[0].Text), "fix: applying it repairs the text");
            d = T.Diagnose("SELECT u.Nmae FROM Users u");
            T.Check(d.Count == 1 && d[0].Fixes.Count == 1 && d[0].Fixes[0].Text == "Name", "fix: column rename");
            d = T.Diagnose("SELECT * FROM Zebra");
            T.Check(d.Count == 1 && d[0].Fixes.Count == 0, "fix: nothing to offer without a close name");
            d = T.Diagnose("SELECT * FROM Foo.Users");
            T.Check(d.Count == 1 && d[0].Fixes.Count == 0 || d.Count == 1 && d[0].Fixes[0].Text == "dbo", "fix: schema typo");
        }


        // ------------------------------------------------------------------------------------------------
        private static void ResultMappingTests()
        {
            string Type(string code) => FirstRegion(code).ResultType;
            T.Eq("dc_clFoo", Type("class C { Task M(){ string sql = \"SELECT a FROM T\"; return GetRecordAsync<dc_clFoo>(sql); } }"), "result type: through a local variable");
            T.Eq("Foo", Type("class C { void M(){ var x = db.Query<Foo>(\"SELECT 1\"); } }"), "result type: direct argument");
            T.Eq("dc_clAngebotVerpackung", Type("class C { void M(){ string sql = $\"SELECT {a}\"; GetComboTypeAsync<dc_clAngebotVerpackung>(sql, true); } }"), "result type: extra arguments are fine");
            T.Eq("Text", Type("class C { void M(){ string sql = \"SELECT 1\"; GetSimpleListAsync<List<Text>>(sql); } }"), "result type: List<T> -> T");
            T.Eq("Foo", Type("class C { void M(){ string sql; sql = \"SELECT 1\"; Run<Models.Foo>(sql); } }"), "result type: assignment and qualified name");
            T.Check(Type("class C { void M(){ var x = db.Query<int>(\"SELECT 1\"); } }") == null, "result type: predefined types are not classes");
            T.Check(Type("class C { void M(){ var x = db.Query<dynamic>(\"SELECT 1\"); } }") == null, "result type: dynamic");
            T.Check(Type("class C { void M(){ string sql = \"SELECT 1\"; Run(sql); } }") == null, "result type: no generic call");
            T.Eq("Foo", Type("class C { void M(){ var x = db.Query<Foo>(string.Format(\"SELECT {0}\", y)); } }"), "result type: through string.Format");

            var schema = ErpSchema();
            List<SqlDiagnostic> Map(string sql, params string[] props)
            {
                var model = SqlModelBuilder.Build(sql, SqlLexer.Tokenize(sql, false), false);
                return SqlResultMapping.Check(model, schema, "dc_clFoo", props);
            }

            var d = Map("SELECT id, bezeichnung, nope FROM dbo.angebot_verpackung", "id", "bezeichnung");
            T.Check(d.Count == 1 && d[0].Message.Contains("'nope'") && d[0].Message.Contains("dc_clFoo"), "mapping: selected column without a property", d.Count > 0 ? d[0].Message : "none");
            T.Eq(0, Map("SELECT id, bezeichnung FROM dbo.angebot_verpackung", "ID", "Bezeichnung").Count, "mapping: case-insensitive");
            T.Eq(0, Map("SELECT * FROM dbo.angebot_verpackung", "id").Count, "mapping: columns that come from * are not judged");
            T.Eq(0, Map("SELECT id FROM dbo.angebot_verpackung").Count, "mapping: unknown class properties -> nothing");
            T.Eq(0, Map("SELECT id FROM dbo.angebot_verpackung", new string[0]).Count, "mapping: class without properties -> nothing");

            d = Map("SELECT bezeichnung AS Bezeichnug FROM dbo.angebot_verpackung", "bezeichnung");
            T.Check(d.Count == 1 && d[0].Fixes.Count == 2 && d[0].Fixes[0].Text == "bezeichnung" && d[0].Fixes[0].Title.StartsWith("Rename alias"), "mapping: alias typo -> rename the alias");
            d = Map("SELECT v.stp, v.preis FROM dbo.angebot_verpackung v", "stp", "Preise");
            string sql2 = "SELECT v.stp, v.preis FROM dbo.angebot_verpackung v";
            T.Check(d.Count == 1 && d[0].Fixes.Count == 2 && d[0].Fixes[0].Text == " AS Preise" && d[0].Fixes[0].Length == 0, "mapping: plain column -> 'AS Property'");
            if (d.Count == 1 && d[0].Fixes.Count == 1)
                T.Eq("SELECT v.stp, v.preis AS Preise FROM dbo.angebot_verpackung v", sql2.Insert(d[0].Fixes[0].Start, d[0].Fixes[0].Text), "mapping: ... and applying it works");
            T.Eq(1, Map("WITH c AS (SELECT id FROM dbo.angebot_verpackung) SELECT id, zzz FROM c", "id").Count, "mapping: main select of a WITH statement");
            T.Eq(0, Map("SELECT d.id FROM (SELECT id, bezeichnung FROM dbo.angebot_verpackung) d", "id").Count, "mapping: subquery columns are not the output");

            // class generation
            var model2 = SqlModelBuilder.Build("SELECT Id, Name, CreatedAt, COUNT(*) cnt FROM Users", SqlLexer.Tokenize("SELECT Id, Name, CreatedAt, COUNT(*) cnt FROM Users", false), false);
            var output = SqlSelectList.ReadTopLevel(model2, T.Schema());
            string cls = SqlResultMapping.GenerateClass("dc_clUser", output.Columns);
            T.Check(cls.Contains("public class dc_clUser") && cls.Contains("public int Id { get; set; }") && cls.Contains("public string Name { get; set; }") &&
                    cls.Contains("public DateTime? CreatedAt { get; set; }") && cls.Contains("public object cnt { get; set; }"), "generate: class from a query", cls);
            T.Eq("decimal", SqlResultMapping.CSharpType("decimal(18,2)", false), "generate: decimal");
            T.Eq("decimal?", SqlResultMapping.CSharpType("money", true), "generate: nullable money");
            T.Eq("string", SqlResultMapping.CSharpType("nvarchar(50)", true), "generate: strings are not marked nullable");
            T.Eq("byte[]", SqlResultMapping.CSharpType("varbinary(max)", true), "generate: binary");
            T.Eq("object", SqlResultMapping.CSharpType("", false), "generate: expression");
            T.Eq("@class", SqlResultMapping.Identifier("class"), "generate: keyword");
            T.Eq("my_col", SqlResultMapping.Identifier("my col"), "generate: spaces");
            T.Eq("_1st", SqlResultMapping.Identifier("1st"), "generate: leading digit");
            output = SqlSelectList.ReadTopLevel(SqlModelBuilder.Build("SELECT * FROM Orders", SqlLexer.Tokenize("SELECT * FROM Orders", false), false), T.Schema());
            T.Check(output.Complete && output.Columns.Count == 4 && output.Columns.All(c => c.FromStar), "generate: * expands from the schema");

            ClassIndexTests();
        }

        private static void ClassIndexTests()
        {
            string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sqltools-idx-" + Guid.NewGuid().ToString("N"));
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "Models"));
                System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "obj"));
                System.IO.File.WriteAllText(System.IO.Path.Combine(root, "App.sln"), "");
                System.IO.File.WriteAllText(System.IO.Path.Combine(root, "Models", "Base.cs"), "namespace N { public class BaseRow { public int id { get; set; } } }");
                string fooPath = System.IO.Path.Combine(root, "Models", "Foo.cs");
                System.IO.File.WriteAllText(fooPath, "namespace N { public class dc_clFoo : BaseRow { public string bezeichnung { get; set; } public decimal preis; public static int Counter { get; set; } private int _hidden = 1; public const int K = 1; } }");
                System.IO.File.WriteAllText(System.IO.Path.Combine(root, "Models", "Rec.cs"), "public record Pair(int A, string B) { public int C { get; init; } }");
                System.IO.File.WriteAllText(System.IO.Path.Combine(root, "obj", "Generated.cs"), "public class dc_clGenerated { public int x { get; set; } }");
                System.IO.File.WriteAllText(System.IO.Path.Combine(root, "Models", "Attr.cs"), """
                    public class dc_clRow : IDbMappable
                    {
                        [DbColumn("spalten_id")] public int SpaltenId { get; set; }
                        [DbColumn("wert_id", tableName: "t")] public int? WertId { get; set; }
                        [DbColumn("attribute", Treatment = TreatAs.JSON)] public List<string> Attribute { get; set; }
                        [SkipMapping] public string Skipped { get; set; }
                        public int rowtype { get; set; }
                    }
                    public class P { [DbColumn("Id")] public int PersonId { get; set; } [DbColumn("Name")] public string Name { get; set; } }
                    public class O
                    {
                        [DbColumn("OrderId")] public int OrderId { get; set; }
                        [DbColumn("", Treatment = TreatAs.SubItem, ColumnMap = "Id = CustId, Name = CustName, Email=CEmail")] public P Customer { get; set; }
                        [DbColumn("", Treatment = TreatAs.SubItem)] public P Seller { get; set; }
                    }
                    public class Plain { public int A { get; set; } public string B { get; set; } }
                    """);
                var index = new ResultClassIndex();
                string dir = System.IO.Path.Combine(root, "Models");
                T.Eq(root, ResultClassIndex.FindRoot(dir), "index: root is the folder with the .sln");

                var props = index.GetProperties(dir, "dc_clFoo", waitForScan: true);
                T.Check(props != null && props.Contains("bezeichnung") && !props.Contains("PREIS") && props.Contains("id"), "index: own, field and inherited properties", props == null ? "null" : string.Join(",", props));
                T.Check(props != null && !props.Contains("Counter") && !props.Contains("K"), "index: static members and constants are not columns");
                var rec = index.GetProperties(dir, "Pair");
                T.Check(rec != null && rec.Contains("A") && rec.Contains("B") && rec.Contains("C"), "index: record parameters");
                T.Check(index.GetProperties(dir, "dc_clGenerated") == null, "index: obj / bin are skipped");
                T.Check(index.GetProperties(dir, "NoSuchClass") == null, "index: unknown class -> null");

                System.IO.File.WriteAllText(fooPath, "namespace N { public class dc_clFoo : BaseRow { public string bezeichnung { get; set; } public int neu { get; set; } } }");
                System.IO.File.SetLastWriteTimeUtc(fooPath, DateTime.UtcNow.AddSeconds(10));
                props = index.GetProperties(dir, "dc_clFoo");
                T.Check(props != null && props.Contains("neu") && !props.Contains("preis"), "index: a changed file is re-read");

                var row = index.GetProperties(dir, "dc_clRow");
                T.Check(row != null && row.Contains("spalten_id") && row.Contains("wert_id") && row.Contains("attribute"), "index: [DbColumn] names are the columns");
                T.Check(row != null && !row.Contains("SpaltenId") && !row.Contains("Skipped") && !row.Contains("rowtype"), "index: property names, [SkipMapping] and unattributed members are not columns");

                var order = index.GetProperties(dir, "O");
                T.Check(order != null && order.Contains("OrderId") && order.Contains("CustId") && order.Contains("CustName") && order.Contains("CEmail"), "index: ColumnMap right-hand sides");
                T.Check(order != null && order.Contains("Id") && order.Contains("Name") && !order.Contains("Customer"), "index: sub item without ColumnMap uses the sub class' columns");
                T.Check(index.GetProperties(dir, "Plain").Contains("A"), "index: class without attributes uses property names");
                T.Eq("SpaltenId", SqlResultMapping.PascalCase("spalten_id"), "generate: snake_case -> PascalCase");
                // the whole chain: C# source -> result type -> index -> mapping check
                string code = "class C { Task M(){ string sql = \"SELECT id, bezeichnung, preiss FROM dbo.angebot_verpackung\"; return GetRecordAsync<dc_clFoo>(sql); } }";
                var region = FirstRegion(code);
                var model = ModelOf(region);
                var diags = SqlResultMapping.Check(model, ErpSchema(), region.ResultType, index.GetProperties(dir, region.ResultType));
                T.Check(diags.Count == 1 && diags[0].Message.Contains("'preiss'"), "chain: C# -> class -> mismatch found", diags.Count > 0 ? diags[0].Message : "none");
            }
            finally
            {
                try { System.IO.Directory.Delete(root, true); } catch (Exception) { }
            }
        }

        // ------------------------------------------------------------------------------------------------
        private static DbSchema ErpSchema()
        {
            var s = new DbSchema { Database = "ERP" };
            DbTable Table(string name, params (string n, string t, bool pk)[] cols)
            {
                var t = new DbTable { Schema = "dbo", Name = name };
                foreach (var c in cols) t.Columns.Add(new DbColumn { Name = c.n, Type = c.t, Pk = c.pk, Nullable = !c.pk });
                s.Tables.Add(t);
                return t;
            }
            Table("angebot_verpackung", ("id", "int", true), ("bezeichnung", "nvarchar(100)", false), ("stp", "int", false), ("fk_artikel_lfd_nr", "int", false), ("preis", "money", false), ("foreingn_code", "nvarchar(50)", false));
            Table("artikelstamm", ("art_lfd_nr", "int", true), ("artikelname", "nvarchar(200)", false));
            Table("angebot_verpackung_sprache", ("id", "int", true), ("fk_verpackung_id", "int", false), ("fk_sprache_id", "int", false), ("bezeichnung", "nvarchar(100)", false));
            Table("sprachen", ("sprache_lfd_nr", "int", true), ("name", "nvarchar(50)", false));
            s.BuildIndex();
            return s;
        }

        /// <summary>The SQL from daAngebotVerpackung.cs, exactly as written there, must not produce a single squiggle.</summary>
        private static void RealWorldTests()
        {
            const string db = "{Globals.databasename}";
            string code = "class C {\n" +
                "void A(){ string sql = $\"\"\"\n" +
                "SELECT v.id, v.bezeichnung, v.stp, v.fk_artikel_lfd_nr, v.preis, a.artikelname, v.foreingn_code\n" +
                "FROM " + db + ".dbo.angebot_verpackung AS v\n" +
                "LEFT JOIN " + db + ".dbo.artikelstamm AS a\n" +
                "    ON v.fk_artikel_lfd_nr = a.art_lfd_nr\n" +
                "WHERE v.id = {mn.sql_num(id)}\n" +
                "\"\"\"; }\n" +
                "void B(){ string sql = $\"\"\"\n" +
                "SELECT av.id,\n" +
                "  MAX(CASE WHEN avs.fk_sprache_id = 1 THEN avs.bezeichnung END) AS de,\n" +
                "  MAX(CASE WHEN avs.fk_sprache_id = 4 THEN avs.bezeichnung END) AS en\n" +
                "FROM " + db + ".dbo.angebot_verpackung AS av\n" +
                "LEFT JOIN " + db + ".dbo.angebot_verpackung_sprache AS avs ON av.id = avs.fk_verpackung_id\n" +
                "WHERE av.id = {mn.sql_num(id)}\n" +
                "group by av.id\n" +
                "\"\"\"; }\n" +
                "void C(){ string sql = $\"\"\"\n" +
                "IF EXISTS (SELECT 1 FROM " + db + ".dbo.angebot_verpackung_sprache\n" +
                "           WHERE fk_verpackung_id = {mn.sql_num(id)}\n" +
                "           AND fk_sprache_id = {mn.sql_num(iSprache)})\n" +
                "BEGIN\n" +
                "    UPDATE " + db + ".dbo.angebot_verpackung_sprache\n" +
                "    SET bezeichnung = {mn.sql_str(bezeichnung)}\n" +
                "    WHERE fk_verpackung_id = {mn.sql_num(id)} AND fk_sprache_id = {mn.sql_num(iSprache)};\n" +
                "END\n" +
                "ELSE\n" +
                "BEGIN\n" +
                "    INSERT INTO " + db + ".dbo.angebot_verpackung_sprache\n" +
                "    (bezeichnung, fk_verpackung_id, fk_sprache_id)\n" +
                "    VALUES({mn.sql_str(bezeichnung)}, {mn.sql_num(id)}, {mn.sql_num(iSprache)});\n" +
                "END\n" +
                "\"\"\"; }\n" +
                "void D(){ string sql = $\"\"\"\n" +
                "SELECT s.sprache_lfd_Nr AS fk_sprache_id,\n" +
                "       ISNULL(bezeichnung, {mn.sql_str(de)}) AS bezeichnung\n" +
                "FROM " + db + ".dbo.sprachen s\n" +
                "LEFT JOIN (\n" +
                "    SELECT *\n" +
                "    FROM " + db + ".dbo.angebot_verpackung_sprache\n" +
                "    WHERE fk_verpackung_id = {mn.sql_num(id)}\n" +
                ") avs ON avs.fk_sprache_id = s.sprache_lfd_nr\n" +
                "\"\"\"; }\n" +
                "void E(){ string sql = $\"\"\"\n" +
                "SELECT s.sprache_lfd_Nr AS fk_sprache_id,\n" +
                "       ISNULL(avs.bezeichnung, {mn.sql_str(de)}) AS bezeichnung\n" +
                "FROM " + db + ".dbo.sprachen s\n" +
                "LEFT JOIN " + db + ".dbo.angebot_verpackung_sprache avs\n" +
                "    ON avs.fk_sprache_id = s.sprache_lfd_nr\n" +
                "    AND avs.fk_verpackung_id = {mn.sql_num(id)}\n" +
                "\"\"\"; }\n" +
                "}";

            var schema = ErpSchema();
            var regions = SqlRegionFinder.Find(CSharpSyntaxTree.ParseText(code).GetRoot(), new DetectionSettings()).OrderBy(r => r.BufferStart).ToList();
            T.Eq(5, regions.Count, "real: five SQL strings found");
            T.Check(regions.All(r => r.IsSql), "real: all are recognised as SQL");

            var settings = HoleCheckSettings.Parse(null, null);
            int total = 0;
            foreach (var r in regions)
            {
                var model = ModelOf(r);
                var problems = SqlDiagnosticsEngine.Check(model, schema).Concat(SqlHoleChecks.Check(model, schema, settings)).ToList();
                total += problems.Count;
                T.Check(problems.Count == 0, "real: no squiggles in: " + r.Text.Text.Substring(0, Math.Min(40, r.Text.Text.Length)).Replace("\n", " "), problems.Count > 0 ? problems[0].Message : "");
            }
            T.Eq(0, total, "real: zero diagnostics over the real queries");

            // the derived table in D gives avs its columns
            var d = ModelOf(regions[3]);
            var avs = d.Sources.First(s => s.Alias == "avs");
            var table = d.Resolve(avs, schema);
            T.Check(table != null && table.Synthetic && !table.Partial && table.FindColumn("fk_sprache_id") != null && table.FindColumn("bezeichnung") != null, "real: the derived table has the columns of angebot_verpackung_sprache");

            // the same queries with mistakes: each is found
            string broken = code.Replace("mn.sql_num(iSprache)})\n", "mn.sql_str(iSprache)})\n").Replace("v.fk_artikel_lfd_nr, v.preis", "v.fk_artikel_lfd_nr, v.preiss");
            var broken1 = SqlRegionFinder.Find(CSharpSyntaxTree.ParseText(broken).GetRoot(), new DetectionSettings()).OrderBy(r => r.BufferStart).ToList();
            int found = 0;
            foreach (var r in broken1)
            {
                var model = ModelOf(r);
                found += SqlDiagnosticsEngine.Check(model, schema).Count + SqlHoleChecks.Check(model, schema, settings).Count;
            }
            T.Eq(2, found, "real: a typo'd column and a mismatched wrapper are both caught");
        }
        private static List<SqlDiagnostic> Syntax(string sql)
        {
            var model = SqlModelBuilder.Build(sql, SqlLexer.Tokenize(sql, false), false);
            return SqlSyntaxChecker.Check(model);
        }

        private static void SyntaxTests()
        {
            T.Eq(0, Syntax("SELECT a, b FROM T WHERE x = 1 ORDER BY a").Count, "syntax: valid statement");
            var d = Syntax("SELECT a, FROM T");
            T.Check(d.Count == 1 && d[0].IsSyntax, "syntax: trailing comma", d.Count > 0 ? d[0].Message : "none");
            T.Eq(1, Syntax("SELECT * FROM T WHERE (x = 1").Count, "syntax: unbalanced parenthesis");
            T.Eq(0, Syntax("SELECT * FROM \u0001.dbo.T WHERE Id = \u0001 AND Name = '\u0001'").Count, "syntax: holes as database, value, inside a literal");
            T.Eq(0, Syntax("SELECT TOP \u0001 * FROM T").Count, "syntax: TOP {n}");
            T.Eq(0, Syntax("SELECT * FROM T WHERE 1 = 1 \u0001").Count, "syntax: a hole that is a SQL fragment is never blamed");
            T.Eq(0, Syntax("SELECT * FROM T \u0001 WHERE x = 1").Count, "syntax: ... also in the middle");
            T.Eq(0, Syntax("SELECT \"\"Name\"\" FROM T").Count, "syntax: C#-escaped quoted identifier");
            T.Eq(0, Syntax("SELECT 1\nGO\nSELECT 2").Count, "syntax: GO is not an error");
            T.Eq(0, Syntax("SELECT * FROM T LIMIT 5").Count, "syntax: other dialects are skipped");
            T.Eq(0, Syntax("SELECT * FROM T WHERE a = :p").Count, "syntax: :named parameters are skipped");
            T.Eq(0, Syntax("IF EXISTS (SELECT 1 FROM T) BEGIN UPDATE T SET a = 1; END ELSE BEGIN INSERT INTO T (a) VALUES (1); END").Count, "syntax: IF / ELSE blocks");

            // offsets must stay valid: the error is reported on the right word
            var sql = "SELECT a FROM T WHERE WHERE x = 1";
            d = Syntax(sql);
            T.Check(d.Count == 1 && sql.Substring(d[0].Start, 5) == "WHERE", "syntax: error offset maps to the offending token", d.Count > 0 ? d[0].Start.ToString() : "none");
        }

        private static void ClassEditorTests()
        {
            string src = """
            namespace N
            {
                public partial class dc_clRow : IDbMappable
                {
                    [DataMember]
                    [DbColumn("spalten_id", tableName: "t")]
                    [ObservableProp]
                    public partial int SpaltenId { get; set; }
                    [DataMember]
                    [DbColumn("attribute", Treatment = TreatAs.JSON)]
                    [NotifyPropChangedFor(nameof(X))]
                    public partial List<string> Attribute { get; set; } // trailing
                    public void PostProcess() { }
                }
            }
            """;
            var ins = ClassEditor.BuildInsertion(src, "dc_clRow", "wert_norm", "string", false);
            T.Check(ins != null && ins.Text.Contains("[DbColumn(\"wert_norm\")]") && ins.Text.Contains("public partial string WertNorm { get; set; }"), "editor: attributed class", ins?.Text);
            T.Check(ins != null && ins.Text.Contains("[DataMember]") && !ins.Text.Contains("Treatment") && !ins.Text.Contains("NotifyProp"), "editor: copies plain attributes only");
            T.Check(ins != null && src.Substring(0, ins.Position).EndsWith("// trailing"), "editor: inserted after the template line and its comment");

            ins = ClassEditor.BuildInsertion(src.Replace("List<string> Attribute", "int Attribute").Replace(", Treatment = TreatAs.JSON", ""), "dc_clRow", "x", "int", false);
            T.Check(ins != null && ins.Text.Contains("[DbColumn(\"x\")]"), "editor: tableName of the template is only copied when it has one");

            ins = ClassEditor.BuildInsertion("class Plain { public int A { get; set; } }", "Plain", "B", "string", true);
            T.Check(ins != null && ins.Text.Contains("public string B { get; set; }") && !ins.Text.Contains("DbColumn"), "editor: plain class stays plain");

            ins = ClassEditor.BuildInsertion("class Empty\n{\n}\n", "Empty", "my_col", "int", true);
            T.Check(ins != null && ins.Text.Contains("[DbColumn(\"my_col\")]") && ins.Text.Contains("public int MyCol { get; set; }"), "editor: empty class uses the option", ins?.Text);

            ins = ClassEditor.BuildInsertion("class P { public int id { get; set; } }", "P", "ID", "int", false);
            T.Eq("ID2", ins?.PropertyName, "editor: name clash gets a number");
            T.Check(ClassEditor.BuildInsertion("class A { }", "Nope", "x", "int", false) == null, "editor: unknown class");
        }
    }
}
