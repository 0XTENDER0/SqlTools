using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using SqlTools.Detection;
using SqlTools.Parsing;
using SqlTools.Schema;

namespace SqlTools.Tests
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Contains("--write-manifest")) { UnifiedSettingsTests.WriteManifest(); return 0; }

            LexerTests();
            NormalizerTests();
            NameTests();
            ContentTests();
            HighlightTests();
            DetectionTests();
            CompletionTests();
            DiagnosticTests();
            SchemaTests();
            RobustnessTests();
            IncrementalTests();
            DatabaseQualifierTests();
            FeatureTests.Run();
            ConnectionIniTests.Run();
            AtomicFileTests.Run();
            UsageTests.Run();
            UnifiedSettingsTests.Run();
            Console.WriteLine($"\n{T.Passed} passed, {T.Failed} failed");
            return T.Failed == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------------------------------------------
        static void LexerTests()
        {
            var text = "SELECT * FROM [Order Details] WHERE x = 'a''b' -- trailing";
            var kinds = SqlLexer.Tokenize(text, false).Select(t => t.Kind).ToArray();
            T.Eq(TokenKind.Word, kinds[0], "lexer: select is a word");
            T.Check(kinds.Contains(TokenKind.QuotedIdentifier), "lexer: bracket identifier");
            T.Eq(1, SqlLexer.Tokenize(text, false).Count(t => t.Kind == TokenKind.String), "lexer: escaped quote stays one string");
            T.Eq(TokenKind.Comment, kinds.Last(), "lexer: line comment");

            var open = SqlLexer.Tokenize("select 1 /* never closed", false);
            T.Eq(TokenKind.Comment, open.Last().Kind, "lexer: unterminated block comment");

            var q = SqlLexer.Tokenize("select \"\"Name\"\" from t", false);
            T.Eq(1, q.Count(t => t.Kind == TokenKind.QuotedIdentifier), "lexer: C#-escaped quoted identifier");

            var raw = SqlLexer.Tokenize("select \"Name\" from t", true);
            T.Eq(1, raw.Count(t => t.Kind == TokenKind.QuotedIdentifier), "lexer: raw-string quoted identifier");

            var vars = SqlLexer.Tokenize("@id @@rowcount :name $1 ?", false).Select(t => t.Kind).ToArray();
            T.Check(vars.All(k => k == TokenKind.Variable), "lexer: parameter styles");

            T.Eq(TokenKind.Word, SqlLexer.Tokenize("#temp", false)[0].Kind, "lexer: temp table is a word");
            T.Eq(TokenKind.Placeholder, SqlLexer.Tokenize("{0}", false)[0].Kind, "lexer: format placeholder");
            T.Eq(TokenKind.Word, SqlLexer.Tokenize("3rdParty", false)[0].Kind, "lexer: 3rdParty is not a number");
            // must never hang or throw on junk
            foreach (var junk in new[] { "'", "[", "\"", "/*", "--", "@", "{", "`", "\u0001\u0001" })
                T.Check(SqlLexer.Tokenize(junk, false) != null, "lexer: survives '" + junk + "'");
        }

        static void NormalizerTests()
        {
            string raw = "SELECT \\\"Name\\\" FROM T\\n WHERE a = 'x\\\\y'";
            string n = CSharpStringNormalizer.Normalize(raw, LiteralStyle.Regular, false);
            T.Eq(raw.Length, n.Length, "normalizer: length preserved");
            T.Check(n.Contains("\"\"Name\"\""), "normalizer: \\\" becomes \"\"");
            string interp = "a{{b}}c\\u0041";
            string ni = CSharpStringNormalizer.Normalize(interp, LiteralStyle.Regular, true);
            T.Eq(interp.Length, ni.Length, "normalizer: interpolated escapes keep length");
            T.Check(!ni.Contains("{") && !ni.Contains("}"), "normalizer: {{ and }} neutralised");
        }

        // ------------------------------------------------------------------------------------------------
        static void NameTests()
        {
            var h = NameHeuristics.Default;
            void N(string name, NameHint expected) => T.Eq(expected, h.Classify(name), "name hint: " + name);
            N("sql", NameHint.Strong);
            N("_sql", NameHint.Strong);
            N("mySql", NameHint.Strong);
            N("getUsersSql", NameHint.Strong);
            N("selectUserSql", NameHint.Strong);
            N("commandText", NameHint.Strong);
            N("CommandText", NameHint.Strong);
            N("sqlConnectionString", NameHint.None);
            N("sqlServerName", NameHint.None);
            N("sqlParam", NameHint.None);
            N("connectionString", NameHint.None);
            N("userQuery", NameHint.Weak);
            N("searchQuery", NameHint.Weak);
            N("queryName", NameHint.None);
            N("x", NameHint.None);
            N("message", NameHint.None);
            T.Eq(NameHint.Strong, h.ClassifyMethod("FromSqlRaw"), "method: FromSqlRaw");
            T.Eq(NameHint.Weak, h.ClassifyMethod("QueryAsync"), "method: QueryAsync");
            T.Eq(NameHint.Strong, h.ClassifyMethod("RunSqlScript"), "method: RunSqlScript");
            T.Eq(NameHint.None, h.ClassifyMethod("WriteLine"), "method: WriteLine");
            T.Check(NameHeuristics.IsDbCommandType("SqlCommand"), "type: SqlCommand");
            T.Check(NameHeuristics.IsDbCommandType("NpgsqlCommand"), "type: NpgsqlCommand");
            T.Check(!NameHeuristics.IsDbCommandType("RelayCommand"), "type: RelayCommand is not SQL");
        }

        static void ContentTests()
        {
            bool Starts(string s) { var t = SqlLexer.Tokenize(s, false); return ContentHeuristics.StartsLikeStatement(s, t); }
            bool Complete(string s) { var t = SqlLexer.Tokenize(s, false); return ContentHeuristics.LooksLikeCompleteSql(s, t); }

            T.Check(Starts("select "), "content: bare select (typing)");
            T.Check(Starts("SELECT * FROM Users"), "content: select statement");
            T.Check(Starts("insert into x"), "content: insert into");
            T.Check(Starts("UPDATE Users SET a = 1"), "content: update set");
            T.Check(Starts("exec dbo.Foo"), "content: exec");
            T.Check(Starts("declare @x int"), "content: declare");
            T.Check(Starts("create table t (id int)"), "content: create table");
            T.Check(!Starts("Select an item from the list."), "content: sentence ending with period is prose");
            T.Check(!Starts("Delete this file"), "content: 'Delete this file' is prose");
            T.Check(!Starts("hello world"), "content: plain text");
            T.Check(!Starts("Server=.;Database=x;Trusted_Connection=true"), "content: connection string");
            T.Check(!Starts("https://example.com/query?select=1"), "content: url");

            T.Check(Complete("SELECT Name FROM Users"), "complete: simple select");
            T.Check(Complete("SELECT * FROM Users WHERE Id = 1"), "complete: select star");
            T.Check(Complete("select top 5 Id from Orders"), "complete: top");
            T.Check(!Complete("Select an item from the list"), "complete: prose without period is still prose");
            T.Check(Complete("update Users set Name = 'x'"), "complete: update");
            T.Check(!Complete("select"), "complete: too short");
        }

        static void HighlightTests()
        {
            string sql = "SELECT COUNT(*) FROM Users u WHERE u.Date > @d AND x IN (1, 2) -- hi\n";
            var tokens = SqlLexer.Tokenize(sql, false);
            var hl = SqlHighlighter.Highlight(sql, tokens);
            SqlClass? At(string word) { int i = sql.IndexOf(word, StringComparison.Ordinal); var r = hl.Where(h => h.Start == i).Select(h => (SqlClass?)h.Class).FirstOrDefault(); return r; }
            T.Eq(SqlClass.Keyword, At("SELECT").Value, "highlight: select");
            T.Eq(SqlClass.Function, At("COUNT").Value, "highlight: count(");
            T.Eq(SqlClass.Operator, At("AND").Value, "highlight: and");
            T.Eq(SqlClass.Variable, At("@d").Value, "highlight: @d");
            T.Eq(SqlClass.Comment, At("-- hi").Value, "highlight: comment");
            T.Eq(SqlClass.Literal, At("1,").Value, "highlight: number");
            T.Check(At("Date") == null, "highlight: u.Date is a member, not a type keyword");
            T.Check(At("Users") == null, "highlight: plain identifier stays uncoloured");

            string cs = "INSERT INTO Users(Name) VALUES (dbo.fn_x(1), left(Name, 2)) JOIN t ON 1=1";
            var h2 = SqlHighlighter.Highlight(cs, SqlLexer.Tokenize(cs, false));
            T.Check(!h2.Any(h => h.Start == cs.IndexOf("Users") && h.Class == SqlClass.Function), "highlight: table name before ( is not a function");
            T.Check(h2.Any(h => h.Start == cs.IndexOf("fn_x") && h.Class == SqlClass.Defined), "highlight: dbo.fn_x( is 'defined'");
            T.Check(h2.Any(h => h.Start == cs.IndexOf("left(") && h.Class == SqlClass.Function), "highlight: left( is a function");
        }

        // ------------------------------------------------------------------------------------------------
        static List<SqlRegion> Regions(string code, DetectionSensitivity s = DetectionSensitivity.Smart)
        {
            var tree = CSharpSyntaxTree.ParseText(code);
            return SqlRegionFinder.Find(tree.GetRoot(), new DetectionSettings { Sensitivity = s });
        }

        static void DetectionTests()
        {
            SqlRegion One(string code, DetectionSensitivity s = DetectionSensitivity.Smart) => Regions(code, s).OrderBy(r => r.BufferStart).First();

            var r = One("class C { string sql = \"SELECT * FROM Users\"; }");
            T.Eq(DetectionTier.Explicit, r.Tier, "detect: sql variable is explicit");
            T.Check(r.IsSql, "detect: sql variable is SQL");

            r = One("class C { string connectionString = \"Server=.;Database=x\"; }");
            T.Check(!r.IsSql, "detect: connection string is not SQL");

            r = One("class C { string sqlConnectionString = \"Server=.;Database=x\"; }");
            T.Check(!r.IsSql, "detect: sqlConnectionString is not SQL");

            r = One("class C { string query = \"\"; }");
            T.Eq(DetectionTier.Hinted, r.Tier, "detect: 'query' is only a hint");
            T.Check(!r.IsSql, "detect: empty 'query' string does not trigger SQL mode (the old false-trigger)");

            r = One("class C { string query = \"select * from x\"; }");
            T.Check(r.IsSql, "detect: 'query' with SQL text is SQL");

            r = One("class C { string searchQuery = \"red shoes\"; }");
            T.Check(!r.IsSql, "detect: search query text is not SQL");

            r = One("class C { string sql = \"\"; }");
            T.Check(r.IsSql, "detect: empty sql string is SQL (so you can start typing)");

            r = One("class C { void M(){ var c = new SqlCommand(\"select 1\", conn); } }");
            T.Eq(DetectionTier.Explicit, r.Tier, "detect: SqlCommand ctor");

            r = One("class C { void M(){ db.Database.ExecuteSqlRaw(\"DELETE FROM x\"); } }");
            T.Eq(DetectionTier.Explicit, r.Tier, "detect: ExecuteSqlRaw");

            r = One("class C { void M(){ var u = conn.Query<User>(\"select * from Users\"); } }");
            T.Check(r.IsSql && r.Tier == DetectionTier.Hinted, "detect: Dapper Query with SQL text");

            r = One("class C { void M(){ list.Execute(\"hello there\"); } }");
            T.Check(!r.IsSql, "detect: Execute(\"hello there\") is not SQL");

            r = One("class C { void M(){\n // language=sql\n var x = \"SELECT 1\";\n } }");
            T.Eq(DetectionTier.Explicit, r.Tier, "detect: // language=sql comment");

            r = One("class C { void M(){ var x = /* language=sql */ \"SELECT 1\"; } }");
            T.Eq(DetectionTier.Explicit, r.Tier, "detect: inline language comment");

            r = Regions("using System.Diagnostics.CodeAnalysis; class C { [StringSyntax(\"sql\")] string Q => \"SELECT 1\"; }").First(x => x.Text.Text == "SELECT 1");
            T.Eq(DetectionTier.Explicit, r.Tier, "detect: [StringSyntax(\"sql\")]");

            r = One("class C { string GetUsersSql() => \"select 1\"; }");
            T.Eq(DetectionTier.Explicit, r.Tier, "detect: expression-bodied method named ...Sql");

            r = One("class C { string Build(){ return \"select 1\"; } string GetSql(){ return \"x\"; } }");
            r = Regions("class C { string GetSql(){ return \"x\"; } }").First();
            T.Eq(DetectionTier.Explicit, r.Tier, "detect: return inside method named GetSql");

            r = One("class C { void M(){ var sql = string.Format(\"SELECT * FROM {0}\", t); } }");
            T.Eq(DetectionTier.Explicit, r.Tier, "detect: string.Format passes its target through");

            r = One("class C { void M(){ var s = $\"SELECT * FROM {table} WHERE Id = {id}\"; } }");
            T.Check(r.IsSql && r.Tier == DetectionTier.Content, "detect: interpolated SQL without hints is content-detected");
            T.Check(r.Text.Text.Contains(SqlLexer.Hole), "detect: interpolation becomes a hole");

            r = One("class C { void M(){ var msg = \"Select an item from the list.\"; } }");
            T.Check(!r.IsSql, "detect: prose is not SQL");

            r = One("class C { void M(){ var s = \"SELECT * FROM Users\"; } }", DetectionSensitivity.Strict);
            T.Check(!r.IsSql, "detect: strict mode ignores unhinted strings");

            r = One("class C { void M(){ var s = \"get x from y where z\"; } }", DetectionSensitivity.Loose);
            T.Check(r.IsSql, "detect: loose mode accepts keyword soup");
            r = One("class C { void M(){ var s = \"get x from y where z\"; } }", DetectionSensitivity.Smart);
            T.Check(!r.IsSql, "detect: smart mode does not");

            // StringBuilder pattern
            var regs = Regions("class C { void M(){ sbSql.AppendLine(\"SELECT 1\"); log.AppendLine(\"SELECT 1\"); } }");
            T.Eq(DetectionTier.Explicit, regs[0].Tier, "detect: StringBuilder named *Sql");
            T.Check(!regs[1].IsSql, "detect: unrelated builder not SQL");

            // concatenation: operands that are not literals become holes, conditional branches are separate regions
            regs = Regions("class C { void M(){ var sql = \"SELECT * \" + \"FROM Users \" + (x ? \"A\" : \"B\") + id; } }");
            var chain = regs.OrderBy(q => q.BufferStart).First();
            T.Eq("SELECT * FROM Users \u0001", chain.Text.Text, "detect: concatenation flattening");
            T.Eq(3, regs.Count, "detect: chain + two conditional branches");

            // verbatim multi-line with doubled quotes
            string code = "class C { string q = @\"SELECT *\r\nFROM Users WHERE Name = \"\"x\"\"\"; }";
            r = One(code);
            T.Check(r.Text.Text.Contains("\"\"x\"\""), "detect: verbatim keeps doubled quotes");

            // raw string
            code = "class C { string sql = \"\"\"\n  SELECT \"Id\" FROM Users\n  \"\"\"; }";
            r = One(code);
            T.Check(r.Text.RawQuotes, "detect: raw string uses single-quote identifiers");
            T.Check(SqlLexer.Tokenize(r.Text.Text, true).Any(t => t.Kind == TokenKind.QuotedIdentifier), "detect: raw string identifier tokenised");

            // offset mapping with escapes
            string cs = "class C { string sql = \"SELECT \\\"Name\\\" FROM T\"; }";
            r = One(cs);
            var seg = r.Text.Segments[0];
            T.Eq("SELECT \\\"Name\\\" FROM T", cs.Substring(seg.BufferStart, seg.Length), "map: segment covers the literal contents exactly");
            T.Eq(seg.Length, r.Text.Text.Length, "map: virtual text has the same length");

            // caret mapping inside empty string
            cs = "class C { string sql = \"\"; }";
            r = One(cs);
            int caret = cs.IndexOf("\"\"") + 1;
            T.Check(r.TryGetVirtualOffset(caret, out var off) && off == 0, "map: caret between empty quotes maps");
            T.Check(!r.TryGetVirtualOffset(caret + 5, out _), "map: caret outside does not map");

            // highlight ranges are in buffer coordinates and inside the string
            cs = "class C { string sql = \"SELECT * FROM Users\"; }";
            r = One(cs);
            var kw = r.GetHighlights().First(h => h.Class == SqlClass.Keyword);
            T.Eq("SELECT", cs.Substring(kw.Start, kw.Length), "map: highlight lands on the word in the editor");

            // regions container lookup
            var set = new SqlRegions(Regions("class C { string a = \"x\"; string sql = \"SELECT 1\"; }"));
            int pos = "class C { string a = \"x\"; string sql = \"SELECT".Length;
            var found = set.FindAt(pos, out _);
            T.Check(found != null && found.Text.Text == "SELECT 1", "regions: FindAt");
            T.Eq(1, set.Active.Count, "regions: only the SQL one is active");

            // nothing blows up on broken code
            foreach (var broken in new[] { "class C { string s = \"abc", "class C { var s = $\"abc {", "class C { var s = @\"abc", "class C { var s = \"\"\"abc" })
                T.Check(Regions(broken) != null, "detect: survives broken code: " + broken);
        }

        // ------------------------------------------------------------------------------------------------
        static void CompletionTests()
        {
            var s = T.Schema();
            SqlCompletionResult R(string x, SqlCompletionSettings st = null) => T.Complete(x, s, st);

            var r = R("SELECT * FROM |");
            T.Eq(ContextKind.Table, T.Kind("SELECT * FROM |").Value, "complete: FROM -> table context");
            T.Check(T.Has(r, "Users") && T.Has(r, "Orders") && T.Has(r, "Sales.Invoices"), "complete: tables (non-default schema qualified)");
            T.Check(!T.HasKind(r, SuggestionKind.Keyword), "complete: no keywords where a table is expected");

            r = R("SELECT u.| FROM Users u");
            T.Eq(5, r.Items.Count, "complete: alias dot lists the table's columns");
            T.Check(T.Has(r, "Name") && T.Has(r, "Email"), "complete: alias dot has Name/Email");
            T.Check(r.Items.All(i => i.Kind == SuggestionKind.Column), "complete: only columns after alias dot");

            r = R("SELECT u.Na| FROM Users u");
            var (_, caret) = T.Caret("SELECT u.Na| FROM Users u");
            T.Eq(2, r.ReplaceLength, "complete: replace span covers the typed word");
            T.Eq(caret - 2, r.ReplaceStart, "complete: replace span starts at the word");

            r = R("SELECT | FROM Users u JOIN Orders o ON u.Id = o.UserId");
            T.Check(T.Has(r, "u.Id") && T.Has(r, "o.Id"), "complete: ambiguous columns are qualified by alias");
            T.Check(T.Has(r, "Name") && T.Has(r, "Total"), "complete: unambiguous columns are not");
            T.Check(T.Has(r, "u") && T.Has(r, "o"), "complete: aliases offered");
            T.Check(T.Has(r, "COUNT") && T.Has(r, "SELECT"), "complete: functions and keywords still present");

            r = R("SELECT | FROM Users u JOIN Orders o ON u.Id = o.UserId", new SqlCompletionSettings { Qualify = ColumnQualification.Never });
            T.Check(T.Has(r, "Id") && !T.Has(r, "u.Id"), "complete: qualification can be turned off");
            r = R("SELECT | FROM Users u JOIN Orders o ON u.Id = o.UserId", new SqlCompletionSettings { Qualify = ColumnQualification.WhenMultipleSources });
            T.Check(T.Has(r, "u.Name") && T.Has(r, "o.Total"), "complete: always qualify with multiple tables");

            r = R("SELECT * FROM Users u JOIN Orders o ON |");
            T.Check(T.Has(r, "o.UserId = u.Id"), "complete: join condition from foreign key");
            T.Eq("o.UserId = u.Id", r.Items.OrderBy(i => i.Rank).First().Insert, "complete: join condition ranks first");

            r = R("SELECT * FROM Orders o JOIN Users u ON |");
            T.Check(T.Has(r, "o.UserId = u.Id"), "complete: join condition works from either side");

            r = R("SELECT * FROM Orders o JOIN OrderItems i ON |");
            T.Check(T.Has(r, "i.OrderId = o.Id"), "complete: FK in the joined table");

            r = R("SELECT * FROM Users WHERE Id IN (SELECT UserId FROM Orders WHERE |)");
            T.Check(T.Has(r, "UserId") && T.Has(r, "Total"), "complete: subquery sees its own table");
            T.Check(T.Has(r, "Email"), "complete: subquery also sees outer table (correlated)");

            r = R("INSERT INTO Users (|");
            T.Eq(ContextKind.InsertColumns, T.Kind("INSERT INTO Users (|").Value, "complete: INSERT column list context");
            T.Eq(5, r.Items.Count, "complete: only the target's columns");

            T.Check(R("-- some comment |") == null, "complete: nothing inside a line comment");
            T.Check(R("SELECT /* x | */ 1") == null, "complete: nothing inside a block comment");
            T.Check(R("SELECT * FROM Users WHERE Name = 'ab|c'") == null, "complete: nothing inside a SQL string literal");
            T.Check(R("SELECT TOP 10| * FROM Users") == null, "complete: nothing right after a number");

            T.Eq(ContextKind.StatementStart, T.Kind("|").Value, "complete: empty text is a statement start");
            r = R("|");
            T.Check(T.Has(r, "SELECT * FROM ") && T.Has(r, "SELECT"), "complete: statement starters and snippets");
            T.Check(T.Kind("|", s, new SqlCompletionSettings { AllowStatementStart = false }) == null, "complete: statement start can be disabled");
            T.Eq(ContextKind.StatementStart, T.Kind("SELECT 1; |").Value, "complete: after a semicolon is a new statement");

            r = R("SELECT * FROM Users u |");
            T.Eq(ContextKind.AfterSource, T.Kind("SELECT * FROM Users u |").Value, "complete: after table alias");
            T.Check(T.Has(r, "WHERE") && T.Has(r, "INNER JOIN") && !T.HasKind(r, SuggestionKind.Column), "complete: clause keywords only");

            T.Eq(ContextKind.DataType, T.Kind("SELECT CAST(x AS |)").Value, "complete: CAST ... AS -> data types");
            T.Eq(ContextKind.DataType, T.Kind("DECLARE @x |").Value, "complete: DECLARE @x -> data types");
            T.Eq(ContextKind.DataType, T.Kind("SELECT CONVERT(|").Value, "complete: CONVERT( -> data types");

            r = R("EXEC |");
            T.Check(T.Has(r, "usp_GetUsers"), "complete: stored procedures after EXEC");

            r = R("SELECT * FROM Sales.|");
            T.Check(T.Has(r, "Invoices") && !T.Has(r, "Users") && r.Items.All(i => i.Insert.StartsWith("Invoices")), "complete: schema dot lists that schema's tables");
            r = R("SELECT * FROM dbo.|");
            T.Check(T.Has(r, "Users") && !T.Has(r, "Invoices"), "complete: dbo dot");
            r = R("SELECT dbo.Users.| FROM dbo.Users");
            T.Check(T.Has(r, "Email"), "complete: schema.table. lists columns");

            r = R("DECLARE @id INT; SELECT @|");
            T.Eq(ContextKind.Variable, T.Kind("DECLARE @id INT; SELECT @|").Value, "complete: @ -> variable context");
            T.Check(T.Has(r, "@id"), "complete: variables declared in the query");
            r = R("SELECT @@|");
            T.Check(T.Has(r, "@@ROWCOUNT"), "complete: system variables");

            r = R("WITH recent AS (SELECT Id FROM Users) SELECT * FROM |");
            T.Check(T.Has(r, "recent") && T.Has(r, "Users"), "complete: CTE names offered");

            r = R("SELECT * FROM [Us|");
            T.Check(r != null && T.Has(r, "Users]"), "complete: inside bracket inserts the name and closes it");
            T.Eq("Order Details", "Order Details", "sanity");
            T.Eq("[Order Details]", SqlCompletionEngine.Quote("Order Details"), "quote: spaces");
            T.Eq("[Order]", SqlCompletionEngine.Quote("Order"), "quote: reserved word");
            T.Eq("Users", SqlCompletionEngine.Quote("Users"), "quote: plain");

            T.Check(R("SELECT zz.| FROM Users u") == null, "complete: unknown qualifier gives nothing");
            T.Check(T.Has(R("SELECT d.| FROM (SELECT 1 a) d"), "a"), "complete: derived table columns come from its select list");
            T.Check(R("SELECT t.| FROM #t t") == null, "complete: temp table columns unknown -> nothing");

            r = R("UPDATE Users SET |");
            T.Check(T.Has(r, "Name"), "complete: UPDATE ... SET offers the table's columns");
            T.Check(T.Has(R("UPDATE Users |"), "SET"), "complete: UPDATE t -> SET");

            // no schema loaded: still useful, never crashes
            var noSchema = T.Complete("SELECT * FROM |", null, null, useDefaultSchema: false);
            T.Check(noSchema == null, "complete: no schema + table context -> nothing (no junk)");
            noSchema = T.Complete("SELECT |", null, null, useDefaultSchema: false);
            T.Check(noSchema != null && T.Has(noSchema, "COUNT"), "complete: no schema still gives keywords and functions");

            // keyword casing
            r = R("sel|", new SqlCompletionSettings { KeywordCase = KeywordCase.MatchTyped });
            T.Check(T.Has(r, "select"), "case: match typed (lowercase)");
            r = R("SEL|", new SqlCompletionSettings { KeywordCase = KeywordCase.MatchTyped });
            T.Check(T.Has(r, "SELECT"), "case: match typed (uppercase)");
            r = R("sel|", new SqlCompletionSettings { KeywordCase = KeywordCase.Lower });
            T.Check(T.Has(r, "select") && !T.Has(r, "SELECT"), "case: lower");

            // default schema inclusion
            r = R("SELECT * FROM |", new SqlCompletionSettings { IncludeDefaultSchema = true });
            T.Check(T.Has(r, "dbo.Users"), "complete: include default schema option");

            // holes in the text
            var text = "SELECT * FROM Users WHERE Id = \u0001 AND Na";
            var toks = SqlLexer.Tokenize(text, false);
            var ctx = SqlCompletionEngine.Analyze(text, false, toks, text.Length, s, new SqlCompletionSettings());
            T.Check(ctx != null && ctx.Kind == ContextKind.Expression, "complete: works after an interpolation hole");
        }

        // ------------------------------------------------------------------------------------------------
        static void DiagnosticTests()
        {
            var d = T.Diagnose("SELECT * FROM Usres");
            T.Eq(1, d.Count, "diag: unknown table flagged");
            T.Check(d.Count > 0 && d[0].Message.Contains("Did you mean 'Users'"), "diag: suggestion for typo", d.Count > 0 ? d[0].Message : "");

            d = T.Diagnose("SELECT u.Nmae FROM Users u");
            T.Eq(1, d.Count, "diag: unknown column flagged");
            T.Check(d.Count > 0 && d[0].Message.Contains("Did you mean 'Name'"), "diag: suggestion for column typo", d.Count > 0 ? d[0].Message : "");

            d = T.Diagnose("SELECT * FROM dbp.Users");
            T.Check(d.Count == 1 && d[0].Message.Contains("schema 'dbp'") && d[0].Message.Contains("'dbo'"), "diag: schema typo", d.Count > 0 ? d[0].Message : "none");

            string[] clean =
            {
                "SELECT u.Id, o.Total FROM Users u JOIN Orders o ON u.Id = o.UserId WHERE u.Name = 'x'",
                "SELECT * FROM #tmp",
                "SELECT * FROM \u0001 t",
                "SELECT * FROM Users_\u0001",
                "SELECT EXTRACT(year FROM CreatedAt) FROM Users",
                "SELECT * FROM sys.objects",
                "WITH c AS (SELECT 1 x) SELECT * FROM c",
                "FETCH NEXT FROM cur INTO @a",
                "SELECT * INTO NewTable FROM Users",
                "SELECT * FROM dbo.GetStuff(1) g",
                "SELECT * FROM STRING_SPLIT('a,b', ',')",
                "SELECT 1 WHERE a IS DISTINCT FROM b",
                "SELECT d.x FROM (SELECT 1 x) d",
                "SELECT u.* FROM Users u",
                "SELECT inserted.Id FROM Users",
                "ALTER TABLE Users ADD CONSTRAINT fk FOREIGN KEY (x) REFERENCES Other(id) ON DELETE CASCADE ON UPDATE CASCADE",
                "SELECT * FROM Users WITH (NOLOCK) u2",
                "DELETE FROM Users WHERE Id = 1",
                "UPDATE Users SET Name = 'x' WHERE Id = 1",
                "INSERT INTO Users (Name) VALUES ('x')",
                "SELECT * FROM Users; SELECT * FROM Orders",
                "SELECT 1; SELECT * FROM Sales.Invoices i WHERE i.Amount > 1"
            };
            foreach (var sql in clean)
            {
                var dd = T.Diagnose(sql);
                T.Check(dd.Count == 0, "diag: no false positive for: " + sql.Replace("\u0001", "{}"), dd.Count > 0 ? dd[0].Message : "");
            }

            // no schema -> no diagnostics at all
            var none = SqlDiagnosticsEngine.Check(SqlModelBuilder.Build("SELECT * FROM Usres", SqlLexer.Tokenize("SELECT * FROM Usres", false), false), null);
            T.Eq(0, none.Count, "diag: nothing without a schema");

            // hover resolution
            string q = "SELECT u.Email FROM Users u";
            var model = SqlModelBuilder.Build(q, SqlLexer.Tokenize(q, false), false);
            var sym = SqlDiagnosticsEngine.Resolve(model, T.Schema(), q.IndexOf("Email") + 2);
            T.Check(sym != null && sym.Column != null && sym.Column.Name == "Email", "hover: column");
            sym = SqlDiagnosticsEngine.Resolve(model, T.Schema(), q.IndexOf("Users") + 1);
            T.Check(sym != null && sym.Table != null && sym.Table.Name == "Users" && sym.Alias == "u", "hover: table with alias");
            sym = SqlDiagnosticsEngine.Resolve(model, T.Schema(), q.IndexOf("u.Email") );
            T.Check(sym != null && sym.Table != null, "hover: alias qualifier");

            // scope math
            string sub = "SELECT * FROM A WHERE x IN (SELECT y FROM B)";
            model = SqlModelBuilder.Build(sub, SqlLexer.Tokenize(sub, false), false);
            T.Eq(2, model.Scopes.Count, "model: subquery gets its own scope");
            T.Eq(1, model.Scopes.Count(x => x.Sources.Any(src => src.LastPart == "B")), "model: B belongs to exactly one scope");
        }

        static void SchemaTests()
        {
            var s = T.Schema();
            var json = s.ToJson();
            var back = DbSchema.FromJson(json, "test");
            T.Eq(s.Tables.Count, back.Tables.Count, "schema: json round trip tables");
            T.Eq(1, back.FindTable("dbo", "Orders").ForeignKeys.Count, "schema: json round trip foreign keys");
            T.Check(back.FindTable(null, "users") != null, "schema: case-insensitive lookup");
            T.Check(back.FindTable("sales", "invoices") != null, "schema: schema-qualified lookup");
            T.Check(back.FindTable(null, "Nope") == null, "schema: missing table");
            T.Eq("Users", Fuzzy.Closest("Usres", s.Tables.Select(t => t.Name)), "fuzzy: transposition");
            T.Eq("Products", Fuzzy.Closest("Prodcts", s.Tables.Select(t => t.Name)), "fuzzy: deletion");
            T.Check(Fuzzy.Closest("Zebra", s.Tables.Select(t => t.Name)) == null, "fuzzy: nothing close");
            T.Check(Fuzzy.Closest("users", s.Tables.Select(t => t.Name)) == null, "fuzzy: identical (case-insens) is not a typo");

            // the sample file shipped in the repo root must load, and be usable for completion + diagnostics
            string dir = AppContext.BaseDirectory;
            string sample = null;
            for (var d = new System.IO.DirectoryInfo(dir); d != null && sample == null; d = d.Parent)
                if (System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "sqltools.schema.sample.json"))) sample = System.IO.Path.Combine(d.FullName, "sqltools.schema.sample.json");
            if (sample != null)
            {
                var sampleSchema = DbSchema.FromJson(System.IO.File.ReadAllText(sample), sample);
                T.Eq(3, sampleSchema.Tables.Count, "sample: three tables");
                T.Check(sampleSchema.FindTable("dbo", "vw_OrderTotals").IsView, "sample: view flag");
                T.Eq(1, sampleSchema.FindTable("dbo", "Orders").ForeignKeys.Count, "sample: foreign key");
                var r = T.Complete("SELECT * FROM Customers c JOIN Orders o ON |", sampleSchema);
                T.Check(T.Has(r, "o.CustomerId = c.Id"), "sample: join suggestion from the sample file");
                var tk = SqlLexer.Tokenize("SELECT * FROM Custmers", false);
                T.Eq(1, SqlDiagnosticsEngine.Check(SqlModelBuilder.Build("SELECT * FROM Custmers", tk, false), sampleSchema).Count, "sample: typo caught");
            }
            else T.Check(false, "sample: sqltools.schema.sample.json not found above " + dir);

            var hand = DbSchema.FromJson("{ \"tables\": [ { \"schema\": \"dbo\", \"name\": \"T\", \"columns\": [ { \"name\": \"A\", \"type\": \"int\" } ] } ] } ", "hand");
            T.Eq(1, hand.Tables.Count, "schema: hand-written minimal json loads");
        }

        static void RobustnessTests()
        {
            var schema = T.Schema();
            string[] samples =
            {
                "WITH r AS (SELECT Id, Name FROM Users WHERE Name LIKE 'a%') SELECT r.Id, o.Total, (SELECT COUNT(*) FROM OrderItems i WHERE i.OrderId = o.Id) c FROM r JOIN Orders o ON o.UserId = r.Id LEFT JOIN [Order Details] d ON d.X = o.Id WHERE o.Total > @min AND o.Status IN (1,2,3) GROUP BY r.Id ORDER BY 1; UPDATE Users SET Name = 'x' FROM Users u WHERE u.Id = 1; INSERT INTO Orders (UserId, Total) VALUES (1, 2.5e3); /* c */ -- done",
                "SELECT \"\"Name\"\", `x`, [a]]b], N'it''s', 0xFF, $1, :p, ?, {0}, \u0001 FROM dbo.fn(1) f CROSS APPLY OPENJSON(f.x) j"
            };
            int calls = 0;
            foreach (var sql in samples)
                for (int len = 0; len <= sql.Length; len++)
                {
                    string part = sql.Substring(0, len);
                    try
                    {
                        var tokens = SqlLexer.Tokenize(part, false);
                        var model = SqlModelBuilder.Build(part, tokens, false);
                        SqlDiagnosticsEngine.Check(model, schema);
                        SqlHighlighter.Highlight(part, tokens);
                        for (int caret = Math.Max(0, len - 2); caret <= len; caret++)
                        {
                            var ctx = SqlCompletionEngine.Analyze(part, false, tokens, caret, schema, new SqlCompletionSettings());
                            if (ctx != null) SqlCompletionEngine.BuildItems(ctx, schema, new SqlCompletionSettings());
                            calls++;
                        }
                    }
                    catch (Exception ex) { T.Check(false, "robust: sql prefix " + len, ex.ToString()); return; }
                }
            T.Check(calls > 500, "robust: exercised " + calls + " caret positions");

            string cs = "using System; class C { string sql = @\"SELECT * FROM Users u\r\nWHERE u.Id = \"\"x\"\"\"; void M(){ var q = $\"select {a} from \" + t + \" where x = {(b ? \"1\" : \"2\")}\"; var r = \"\"\"\n  SELECT 1\n  \"\"\"; db.Query<int>(\"select 1\"); string s = \"a\\\"b\"; } }";
            for (int len = 0; len <= cs.Length; len++)
            {
                try { SqlRegionFinder.Find(CSharpSyntaxTree.ParseText(cs.Substring(0, len)).GetRoot(), new DetectionSettings()).ForEach(r => { r.GetHighlights(); }); }
                catch (Exception ex) { T.Check(false, "robust: C# prefix " + len, ex.GetType().Name + ": " + ex.Message); return; }
            }
            T.Check(true, "robust: C# prefixes");

            // performance on a big file: 3000 methods, each with a few strings
            var sb = new System.Text.StringBuilder("class Big {\n");
            for (int i = 0; i < 3000; i++)
                sb.Append("  void M" + i + "(){ var sql = \"SELECT a, b, c FROM Users u JOIN Orders o ON u.Id = o.UserId WHERE u.Id = " + i + "\"; var msg = \"Something happened here " + i + "\"; Log(\"x\" + y + \"z\"); }\n");
            sb.Append("}");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var tree = CSharpSyntaxTree.ParseText(sb.ToString());
            long parse = sw.ElapsedMilliseconds;
            sw.Restart();
            var regions = new SqlRegions(SqlRegionFinder.Find(tree.GetRoot(), new DetectionSettings()));
            long find = sw.ElapsedMilliseconds;
            sw.Restart();
            var again = SqlRegionFinder.Find(tree.GetRoot(), new DetectionSettings());
            long findWarm = sw.ElapsedMilliseconds;
            sw.Restart();
            int ranges = 0;
            foreach (var r in regions.ActiveIntersecting(0, 20000)) ranges += r.GetHighlights().Count;
            long hl = sw.ElapsedMilliseconds;
            Console.WriteLine($"perf: {sb.Length / 1024} KB file, {regions.All.Count} strings ({regions.Active.Count} SQL): roslyn parse {parse} ms, region scan {find} ms (warm {findWarm} ms), highlight visible window {hl} ms");
            T.Check(find < 1500, "perf: region scan of a 3000-method file under 1.5 s (took " + find + " ms)");

            // span-limited discovery (what the classifier / completion actually use)
            var cache = new Dictionary<int, SqlRegion>();
            string big = sb.ToString();
            int mid = big.IndexOf("void M1500(");
            var window = new Microsoft.CodeAnalysis.Text.TextSpan(mid, 3000);
            sw.Restart();
            var local = SqlRegionFinder.Find(tree.GetRoot(), new DetectionSettings(), window, cache);
            long span1 = sw.ElapsedMilliseconds;
            sw.Restart();
            for (int i = 0; i < 100; i++) SqlRegionFinder.Find(tree.GetRoot(), new DetectionSettings(), window, cache);
            double spanWarm = sw.ElapsedMilliseconds / 100.0;
            Console.WriteLine($"perf: visible-window discovery {span1} ms cold, {spanWarm:F2} ms warm ({local.Count} strings)");
            T.Check(local.Count > 0 && local.Count < 100, "perf: window returns only nearby strings (got " + local.Count + ")");
            T.Check(spanWarm < 5, "perf: warm window discovery is a few ms at most (" + spanWarm + ")");
            T.Check(ReferenceEquals(local[0], SqlRegionFinder.Find(tree.GetRoot(), new DetectionSettings(), window, cache)[0]), "perf: cache returns the same region object");
        }

        static void IncrementalTests()
        {
            // Mirrors SqlDocumentModel.Parse: apply the editor's changes (old-text coordinates, several per edit) to a
            // SourceText, update the tree incrementally, and require the same answer as a from-scratch parse.
            string text = "using System;\nclass C {\n  string sql = @\"SELECT * FROM Users\r\nWHERE Id = 1\";\n  void M(){ var q = $\"select {a} from t\" + \"x\"; Run(\"hello\"); }\n}\n";
            var rnd = new Random(12345);
            var src = Microsoft.CodeAnalysis.Text.SourceText.From(text);
            var tree = CSharpSyntaxTree.ParseText(src);
            string[] inserts = { "\"", "a", " ", "\n", "@\"", "$\"", "select ", "{x}", "\\", "'", "/*", "*/", "\"\"\"", ";" };
            int mismatches = 0, steps = 600, multi = 0;

            for (int step = 0; step < steps; step++)
            {
                // 1-3 non-overlapping changes in old coordinates, sorted ascending (that is what the editor gives us)
                int count = rnd.Next(1, 4);
                var positions = Enumerable.Range(0, count).Select(_ => rnd.Next(0, text.Length + 1)).OrderBy(x => x).ToList();
                var changes = new List<Microsoft.CodeAnalysis.Text.TextChange>();
                int lastEnd = -1;
                foreach (var pos in positions)
                {
                    if (pos < lastEnd) continue;
                    int del = text.Length - pos > 0 && rnd.Next(3) == 0 ? rnd.Next(0, Math.Min(4, text.Length - pos) + 1) : 0;
                    if (pos + del > text.Length) del = text.Length - pos;
                    string ins = rnd.Next(4) == 0 ? "" : inserts[rnd.Next(inserts.Length)];
                    changes.Add(new Microsoft.CodeAnalysis.Text.TextChange(new Microsoft.CodeAnalysis.Text.TextSpan(pos, del), ins));
                    lastEnd = pos + del;
                }
                if (changes.Count > 1) multi++;

                var next = src.WithChanges(changes);
                var expected = new System.Text.StringBuilder(text);
                for (int i = changes.Count - 1; i >= 0; i--)
                    expected.Remove(changes[i].Span.Start, changes[i].Span.Length).Insert(changes[i].Span.Start, changes[i].NewText);

                if (next.ToString() != expected.ToString()) { mismatches++; continue; }

                var incTree = tree.WithChangedText(next);
                var fresh = CSharpSyntaxTree.ParseText(expected.ToString());
                var a = SqlRegionFinder.Find(incTree.GetRoot(), new DetectionSettings()).Select(r => r.Text.Text + "|" + r.Tier + "|" + r.IsSql).ToList();
                var b = SqlRegionFinder.Find(fresh.GetRoot(), new DetectionSettings()).Select(r => r.Text.Text + "|" + r.Tier + "|" + r.IsSql).ToList();
                if (!a.SequenceEqual(b) || incTree.GetRoot().ToFullString() != expected.ToString()) { mismatches++; Console.WriteLine("incremental mismatch at step " + step); break; }

                text = expected.ToString();
                src = next;
                tree = incTree;
            }
            T.Eq(0, mismatches, "incremental: " + steps + " random edits (" + multi + " multi-change) match a fresh parse");
        }

        static void DatabaseQualifierTests()
        {
            var r = T.Complete("SELECT u.| FROM \u0001.dbo.Users u");
            T.Check(r != null && r.Items.Count == 5 && T.Has(r, "Email"), "dbq: alias columns through {db}.dbo.Table");
            r = T.Complete("SELECT * FROM \u0001.dbo.|");
            T.Check(T.Has(r, "Users") && !T.Has(r, "Invoices"), "dbq: tables after {db}.dbo.");
            r = T.Complete("SELECT * FROM \u0001.|");
            T.Check(T.Has(r, "dbo") && T.Has(r, "Sales") && !T.HasKind(r, SuggestionKind.Keyword), "dbq: schemas after {db}.");
            r = T.Complete("SELECT * FROM \u0001.dbo.Users u JOIN \u0001.dbo.Orders o ON |");
            T.Check(T.Has(r, "o.UserId = u.Id"), "dbq: FK join through {db}.dbo.");
            r = T.Complete("INSERT INTO \u0001.dbo.Users (|");
            T.Check(r != null && r.Items.Count == 5, "dbq: INSERT column list through {db}.dbo.");
            r = T.Complete("SELECT | FROM \u0001..Users");
            T.Check(T.Has(r, "Email"), "dbq: {db}..Table");

            T.Eq(1, T.Diagnose("SELECT * FROM \u0001.dbo.Usres").Count, "dbq: typo caught behind {db}.dbo.");
            T.Eq(1, T.Diagnose("SELECT u.Nmae FROM \u0001.dbo.Users u").Count, "dbq: column typo behind {db}.dbo.");
            T.Eq(0, T.Diagnose("SELECT * FROM \u0001.dbo.Users u JOIN \u0001.dbo.Orders o ON o.UserId = u.Id").Count, "dbq: no false positives");
            T.Eq(0, T.Diagnose("SELECT * FROM \u0001.dbo.\u0001").Count, "dbq: hole as table name stays silent");

            var s = T.Schema(); s.Database = "ERP";
            T.Eq(0, T.Diagnose("SELECT * FROM Other.dbo.Whatever", s).Count, "dbq: other literal database stays silent");
            T.Eq(1, T.Diagnose("SELECT * FROM ERP.dbo.Usres", s).Count, "dbq: own literal database is checked");
            T.Check(T.Has(T.Complete("SELECT * FROM ERP.dbo.|", s), "Users"), "dbq: ERP.dbo.| lists tables");

            string q = "SELECT Email FROM \u0001.dbo.Users";
            var model = SqlModelBuilder.Build(q, SqlLexer.Tokenize(q, false), false);
            var sym = SqlDiagnosticsEngine.Resolve(model, T.Schema(), q.IndexOf("Email") + 2);
            T.Check(sym != null && sym.Column != null && sym.Column.Name == "Email", "hover: unqualified column");
            q = "SELECT Name FROM Users u JOIN Products p ON 1=1";
            model = SqlModelBuilder.Build(q, SqlLexer.Tokenize(q, false), false);
            sym = SqlDiagnosticsEngine.Resolve(model, T.Schema(), q.IndexOf("Name") + 1);
            T.Check(sym != null && sym.AlsoIn != null && sym.AlsoIn.Contains("Products"), "hover: ambiguous unqualified column lists the other table");
        }
    }
}
