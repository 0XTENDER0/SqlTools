using System;
using System.Collections.Generic;

namespace SqlTools.Parsing
{
    internal enum WordCategory { Keyword, Function, Operator, DataType }

    internal static class SqlVocabulary
    {
        private static HashSet<string> Set(params string[] words) => new HashSet<string>(words, StringComparer.OrdinalIgnoreCase);

        // ---- Highlighting sets (kept equivalent to the original extension so existing colours look the same) ----

        public static readonly HashSet<string> Keywords = Set(
            "select", "insert", "delete", "update",
            "into", "values", "truncate", "distinct", "with", "from",
            "union", "except", "intersect", "where", "of", "off", "rule",
            "group", "order", "by", "asc", "desc", "over", "offsets", "limit", "offset", "top",
            "on", "as", "go", "database", "allocate", "deallocate", "dump", "tsequal",
            "create", "alter", "drop", "add", "column", "constraint", "cascade", "identity", "check", "nocheck", "unique",
            "table", "function", "procedure", "proc", "index", "view", "schema", "trigger", "close", "percent", "plan",
            "declare", "set", "full", "collate", "varying", "nonclustered", "clustered", "statistics", "national",
            "if", "begin", "else", "end", "for", "while", "goto", "break", "continue", "revert", "revoke", "browse",
            "case", "when", "then", "restrict", "kill", "load", "merge", "current", "default", "primary", "key", "references",
            "transaction", "tran", "commit", "rollback", "external", "raiserror", "throw", "try", "catch", "file", "fillfactor", "read", "foreign",
            "reconfigure", "freetext", "authorization", "replication", "backup", "restore", "distributed",
            "exec", "execute", "return", "returns", "print", "use", "exit", "openxml", "openrowset", "openquery",
            "dbcc", "fetch", "open", "next", "inserted", "deleted", "output", "returning", "using", "rows", "only", "first", "last",
            "grant", "deny", "cursor", "pivot", "unpivot", "loop", "apply", "nolock", "readonly",
            "current_timestamp", "current_date", "current_user", "session_user", "system_user", "ilike");

        public static readonly HashSet<string> DataTypes = Set(
            "bigint", "numeric", "bit", "smallint", "decimal", "smallmoney", "int", "integer", "tinyint", "money", "float", "real",
            "date", "datetimeoffset", "datetime2", "smalldatetime", "datetime", "time", "timestamp", "rowversion",
            "char", "varchar", "text", "nchar", "nvarchar", "ntext",
            "binary", "varbinary", "image", "hierarchyid", "uniqueidentifier", "sql_variant", "xml", "geometry", "geography",
            "boolean", "bool", "serial", "bigserial", "jsonb");

        /// <summary>Logical operators and join words (coloured with the operator colour, as before).</summary>
        public static readonly HashSet<string> Operators = Set(
            "join", "inner", "outer", "left", "right", "cross", "natural",
            "and", "or", "is", "null", "not", "in", "like", "between", "having", "exists", "all", "any", "some");

        public static readonly HashSet<string> Functions = Set(
            "count", "count_big", "sum", "min", "max", "avg", "row_number", "rank", "dense_rank", "ntile", "lag", "lead",
            "abs", "degrees", "rand", "acos", "exp", "round", "asin", "floor", "sign", "atan", "log", "sin", "atan2", "log10", "sqrt", "ceiling", "ceil", "pi", "square", "cos", "power", "tan", "cot", "radians",
            "newid", "newsequentialid", "isnull", "nullif", "coalesce", "choose", "iif", "ifnull", "nvl",
            "left", "right", "substring", "substr", "trim", "ltrim", "rtrim", "upper", "lower", "charindex", "len", "length", "stuff", "format", "unicode", "replace",
            "reverse", "soundex", "quotename", "patindex", "string_agg", "string_split", "string_escape", "str", "concat", "concat_ws",
            "space", "translate", "ascii", "replicate", "difference",
            "getdate", "getutcdate", "sysdatetime", "sysdatetimeoffset", "isdate", "dateadd", "datediff", "datediff_big", "datepart", "datename", "eomonth", "dateformat",
            "datefromparts", "datetime2fromparts", "datetimefromparts", "datetimeoffsetfromparts", "smalldatetimefromparts", "timefromparts",
            "sysutcdatetime", "switchoffset", "todatetimeoffset", "year", "month", "day", "now",
            "convert", "cast", "parse", "try_convert", "try_cast", "try_parse",
            "isjson", "json_value", "json_query", "json_modify", "openjson",
            "scope_identity", "ident_current", "object_id", "db_id", "suser_sname", "newid",
            "approx_count_distinct", "checksum_agg", "grouping", "grouping_id", "stdev", "stdevp", "var", "varp", "checksum", "binary_checksum",
            "first_value", "last_value", "exists");

        public static readonly HashSet<string> SystemVariables = Set(
            "@@datefirst", "@@cursor_rows", "@@fetch_status", "@@dbts", "@@langid", "@@language", "@@lock_timeout", "@@max_connections",
            "@@max_precision", "@@nestlevel", "@@options", "@@remserver", "@@servername", "@@servicename", "@@textsize", "@@version",
            "@@rowcount", "@@identity", "@@error", "@@trancount", "@@spid", "@@procid");

        /// <summary>Words that can follow a table name and therefore are never an alias.</summary>
        public static readonly HashSet<string> ClauseWords = Set(
            "where", "on", "join", "inner", "left", "right", "full", "cross", "outer", "natural", "group", "order", "having",
            "union", "intersect", "except", "set", "values", "limit", "offset", "fetch", "for", "window", "option", "using",
            "when", "then", "output", "returning", "with", "select", "from", "into", "and", "or", "not", "is", "pivot", "unpivot",
            "tablesample", "go", "apply", "lateral", "top", "update", "delete", "insert", "merge", "exec", "execute", "declare");

        public static bool IsStatementKeyword(string word) => StatementStarters.Contains(word);

        public static readonly HashSet<string> StatementStarters = Set(
            "select", "insert", "update", "delete", "merge", "with", "exec", "execute", "create", "alter", "drop", "truncate",
            "declare", "set", "if", "begin", "use", "grant", "revoke", "backup", "restore", "print", "while", "return");

        // ---- Completion lists (curated, so you don't get TSEQUAL / KILL / DUMP noise) ----

        public sealed class Entry
        {
            public Entry(string name, WordCategory category) { Name = name; Category = category; }
            public string Name { get; }
            public WordCategory Category { get; }
        }

        private static readonly string[] CompletionKeywordNames =
        {
            "select", "insert", "into", "update", "delete", "merge", "truncate", "from", "where", "group by", "order by", "having",
            "distinct", "top", "values", "set", "as", "on", "asc", "desc", "union", "union all", "except", "intersect",
            "inner join", "left join", "right join", "full join", "cross join", "outer apply", "cross apply", "join",
            "case", "when", "then", "else", "end", "with", "over", "partition by", "offset", "fetch next", "rows only", "limit",
            "create", "alter", "drop", "table", "view", "index", "procedure", "function", "trigger", "schema", "database",
            "add", "column", "constraint", "primary key", "foreign key", "references", "unique", "check", "default", "identity", "cascade",
            "declare", "begin", "if", "else", "while", "return", "exec", "execute", "print", "go", "use",
            "begin transaction", "commit", "rollback", "try", "catch", "throw", "output", "returning", "using", "nolock"
        };

        private static readonly string[] CompletionOperatorNames =
        {
            "and", "or", "not", "in", "is null", "is not null", "like", "between", "exists", "not exists", "all", "any", "some", "null"
        };

        private static readonly string[] CompletionFunctionNames =
        {
            "count", "count_big", "sum", "min", "max", "avg", "string_agg", "row_number", "rank", "dense_rank", "ntile", "lag", "lead",
            "abs", "round", "floor", "ceiling", "power", "sqrt", "rand",
            "isnull", "nullif", "coalesce", "iif", "choose", "newid",
            "len", "left", "right", "substring", "trim", "ltrim", "rtrim", "upper", "lower", "replace", "concat", "concat_ws",
            "charindex", "patindex", "stuff", "format", "string_split", "reverse", "replicate", "quotename",
            "getdate", "getutcdate", "sysdatetime", "dateadd", "datediff", "datepart", "datename", "eomonth", "year", "month", "day",
            "cast", "convert", "try_cast", "try_convert", "try_parse", "parse",
            "json_value", "json_query", "json_modify", "isjson", "openjson", "scope_identity", "object_id"
        };

        public static readonly IReadOnlyList<Entry> CompletionKeywords = Build(CompletionKeywordNames, WordCategory.Keyword);
        public static readonly IReadOnlyList<Entry> CompletionOperators = Build(CompletionOperatorNames, WordCategory.Operator);
        public static readonly IReadOnlyList<Entry> CompletionFunctions = Build(CompletionFunctionNames, WordCategory.Function);
        public static readonly IReadOnlyList<Entry> CompletionDataTypes = Build(new[]
        {
            "bit", "tinyint", "smallint", "int", "bigint", "decimal", "numeric", "money", "smallmoney", "float", "real",
            "char", "varchar", "nchar", "nvarchar", "text", "ntext", "date", "time", "datetime", "datetime2", "smalldatetime", "datetimeoffset",
            "binary", "varbinary", "image", "rowversion", "uniqueidentifier", "xml", "sql_variant", "hierarchyid", "geometry", "geography",
            "varchar(max)", "nvarchar(max)", "varbinary(max)"
        }, WordCategory.DataType);

        /// <summary>Things that can legally follow "FROM table [alias]".</summary>
        public static readonly IReadOnlyList<Entry> AfterSourceKeywords = Build(new[]
        {
            "where", "inner join", "left join", "right join", "full join", "cross join", "outer apply", "cross apply", "join",
            "group by", "order by", "having", "union", "union all", "on", "as", "with (nolock)", "for json path", "for xml path", "offset", "limit"
        }, WordCategory.Keyword);

        /// <summary>Keyword snippets offered at the very start of a statement.</summary>
        public static readonly IReadOnlyList<KeyValuePair<string, string>> StatementSnippets = new[]
        {
            new KeyValuePair<string, string>("SELECT * FROM", "SELECT * FROM "),
            new KeyValuePair<string, string>("SELECT TOP 100 * FROM", "SELECT TOP 100 * FROM "),
            new KeyValuePair<string, string>("SELECT COUNT(*) FROM", "SELECT COUNT(*) FROM "),
            new KeyValuePair<string, string>("INSERT INTO", "INSERT INTO "),
            new KeyValuePair<string, string>("UPDATE ... SET ... WHERE", "UPDATE  SET  WHERE "),
            new KeyValuePair<string, string>("DELETE FROM ... WHERE", "DELETE FROM  WHERE ")
        };

        public static readonly IReadOnlyList<Entry> StatementStartKeywords = Build(new[]
        {
            "select", "insert into", "update", "delete from", "merge", "with", "exec", "declare", "create table", "alter table",
            "drop table", "truncate table", "begin transaction", "if", "set", "use"
        }, WordCategory.Keyword);

        private static IReadOnlyList<Entry> Build(IEnumerable<string> names, WordCategory cat)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<Entry>();
            foreach (var n in names) if (seen.Add(n)) list.Add(new Entry(n, cat));
            return list;
        }
    }
}
