using System;
using System.Collections.Generic;
using System.Linq;
using SqlTools.Parsing;
using SqlTools.Schema;

namespace SqlTools.Tests
{
    internal static class T
    {
        public static int Passed, Failed;
        public static void Check(bool condition, string name, string detail = null)
        {
            if (condition) { Passed++; return; }
            Failed++;
            Console.WriteLine("FAIL: " + name + (detail != null ? "  -> " + detail : ""));
        }
        public static void Eq<TV>(TV expected, TV actual, string name) =>
            Check(Equals(expected, actual), name, "expected [" + expected + "] but got [" + actual + "]");

        public static DbSchema Schema()
        {
            var s = new DbSchema();
            DbTable Table(string schema, string name, params (string n, string t, bool pk)[] cols)
            {
                var t = new DbTable { Schema = schema, Name = name };
                foreach (var c in cols) t.Columns.Add(new DbColumn { Name = c.n, Type = c.t, Pk = c.pk, Nullable = !c.pk });
                s.Tables.Add(t);
                return t;
            }
            Table("dbo", "Users", ("Id", "int", true), ("Name", "nvarchar(50)", false), ("Email", "nvarchar(100)", false), ("CreatedAt", "datetime", false), ("Date", "date", false));
            var orders = Table("dbo", "Orders", ("Id", "int", true), ("UserId", "int", false), ("Total", "decimal(18,2)", false), ("Status", "int", false));
            orders.ForeignKeys.Add(new DbForeignKey { Columns = { "UserId" }, RefSchema = "dbo", RefTable = "Users", RefColumns = { "Id" } });
            var items = Table("dbo", "OrderItems", ("OrderId", "int", true), ("ProductId", "int", true), ("Qty", "int", false));
            items.ForeignKeys.Add(new DbForeignKey { Columns = { "OrderId" }, RefSchema = "dbo", RefTable = "Orders", RefColumns = { "Id" } });
            Table("dbo", "Products", ("Id", "int", true), ("Name", "nvarchar(100)", false), ("Price", "money", false));
            Table("Sales", "Invoices", ("Id", "int", true), ("Amount", "money", false));
            s.Procedures.Add(new DbRoutine { Schema = "dbo", Name = "usp_GetUsers" });
            s.BuildIndex();
            return s;
        }

        /// <summary>Put '|' where the caret is.</summary>
        public static (string text, int caret) Caret(string withCaret)
        {
            int i = withCaret.IndexOf('|');
            return (withCaret.Remove(i, 1), i);
        }

        public static SqlCompletionResult Complete(string withCaret, DbSchema schema = null, SqlCompletionSettings settings = null, bool useDefaultSchema = true, bool raw = false)
        {
            var (text, caret) = Caret(withCaret);
            var tokens = SqlLexer.Tokenize(text, raw);
            settings = settings ?? new SqlCompletionSettings();
            schema = useDefaultSchema ? (schema ?? Schema()) : schema;
            var ctx = SqlCompletionEngine.Analyze(text, raw, tokens, caret, schema, settings);
            return ctx == null ? null : SqlCompletionEngine.BuildItems(ctx, schema, settings);
        }

        public static ContextKind? Kind(string withCaret, DbSchema schema = null, SqlCompletionSettings settings = null)
        {
            var (text, caret) = Caret(withCaret);
            var ctx = SqlCompletionEngine.Analyze(text, false, SqlLexer.Tokenize(text, false), caret, schema ?? Schema(), settings ?? new SqlCompletionSettings());
            return ctx?.Kind;
        }

        public static List<SqlDiagnostic> Diagnose(string sql, DbSchema schema = null)
        {
            var tokens = SqlLexer.Tokenize(sql, false);
            var model = SqlModelBuilder.Build(sql, tokens, false);
            return SqlDiagnosticsEngine.Check(model, schema ?? Schema());
        }

        public static string[] Names(SqlCompletionResult r) => r?.Items.Select(i => i.Insert).ToArray() ?? new string[0];
        public static bool Has(SqlCompletionResult r, string insert) => r != null && r.Items.Any(i => i.Insert == insert);
        public static bool HasKind(SqlCompletionResult r, SuggestionKind k) => r != null && r.Items.Any(i => i.Kind == k);
    }
}
