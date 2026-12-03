using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SqlTools.Parsing
{
    internal enum NameHint { None, Weak, Strong }

    /// <summary>
    /// Decides whether an identifier (variable, property, parameter, method name) suggests that the string it
    /// receives is SQL. Strong = "sql" style names, Weak = names that are SQL-ish but ambiguous ("query", "command").
    /// </summary>
    internal sealed class NameHeuristics
    {
        // A hint is cancelled when one of these words sits directly next to it: "sqlConnection", "sqlServerName",
        // "sqlParam" are about something else. Words elsewhere in the name are fine ("getUsersSql", "selectUserSql").
        private static readonly string[] AfterExclusions =
        {
            "connection", "connstr", "conn", "server", "provider", "driver", "dialect", "path", "file", "folder", "url", "uri", "host",
            "password", "pwd", "user", "login", "error", "message", "msg", "exception", "name", "version", "type", "param", "builder",
            "parser", "reader", "helper", "factory", "adapter", "expr", "expression"
        };

        private static readonly string[] BeforeExclusions =
        {
            "connection", "conn", "param", "parameter", "provider", "driver", "dialect", "server"
        };

        public static readonly string DefaultStrong = "sql;commandtext;cmdtext;tsql";
        public static readonly string DefaultWeak = "query;statement;stmt;command;cmd;select;insert;update;delete";

        private readonly string[] _strong;
        private readonly string[] _weak;

        public NameHeuristics(string strongHints, string weakHints)
        {
            _strong = Split(strongHints ?? DefaultStrong);
            _weak = Split(weakHints ?? DefaultWeak);
        }

        public static NameHeuristics Default { get; } = new NameHeuristics(DefaultStrong, DefaultWeak);

        public NameHint Classify(string name)
        {
            if (string.IsNullOrEmpty(name)) return NameHint.None;
            string n = name.TrimStart('_', '@').ToLowerInvariant();
            if (n.StartsWith("m_")) n = n.Substring(2);
            if (n.Length < 3) return NameHint.None;

            foreach (var hint in _strong)
                if (HasUnexcludedOccurrence(n, hint)) return NameHint.Strong;
            foreach (var hint in _weak)
                if (HasUnexcludedOccurrence(n, hint)) return NameHint.Weak;
            return NameHint.None;
        }

        private static bool HasUnexcludedOccurrence(string name, string hint)
        {
            int idx = name.IndexOf(hint, StringComparison.Ordinal);
            while (idx >= 0)
            {
                string before = name.Substring(0, idx);
                string after = name.Substring(idx + hint.Length);
                bool excluded = AfterExclusions.Any(e => after.StartsWith(e, StringComparison.Ordinal)) ||
                                BeforeExclusions.Any(e => before.EndsWith(e, StringComparison.Ordinal));
                if (!excluded) return true;
                idx = name.IndexOf(hint, idx + 1, StringComparison.Ordinal);
            }
            return false;
        }

        private static string[] Split(string list) =>
            list.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim().ToLowerInvariant()).Where(s => s.Length > 0).ToArray();

        // ---- Method / type based hints ----

        private static readonly HashSet<string> StrongMethods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "FromSqlRaw", "FromSqlInterpolated", "FromSql", "ExecuteSqlRaw", "ExecuteSqlRawAsync", "ExecuteSqlInterpolated",
            "ExecuteSqlInterpolatedAsync", "ExecuteSql", "ExecuteSqlAsync", "ExecuteSqlCommand", "ExecuteSqlCommandAsync",
            "SqlQuery", "SqlQueryRaw", "SqlQueryInterpolated"
        };

        private static readonly HashSet<string> WeakMethods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Query", "QueryAsync", "QueryFirst", "QueryFirstAsync", "QueryFirstOrDefault", "QueryFirstOrDefaultAsync",
            "QuerySingle", "QuerySingleAsync", "QuerySingleOrDefault", "QuerySingleOrDefaultAsync", "QueryMultiple", "QueryMultipleAsync",
            "Execute", "ExecuteAsync", "ExecuteScalar", "ExecuteScalarAsync", "ExecuteReader", "ExecuteReaderAsync",
            "ExecuteQuery", "ExecuteNonQuery", "RunQuery", "Exec"
        };

        private static readonly Regex DbCommandType = new Regex(
            @"^(Sql|Npgsql|MySql|MariaDb|Sqlite|SQLite|Oracle|OleDb|Odbc|Db|Fb|Firebird|DB2|Ifx|Hana)\w*(Command|DataAdapter)$", RegexOptions.Compiled);

        public NameHint ClassifyMethod(string methodName)
        {
            if (string.IsNullOrEmpty(methodName)) return NameHint.None;
            if (StrongMethods.Contains(methodName)) return NameHint.Strong;
            if (WeakMethods.Contains(methodName)) return NameHint.Weak;
            return Classify(methodName);
        }

        public static bool IsDbCommandType(string typeName) => !string.IsNullOrEmpty(typeName) && DbCommandType.IsMatch(typeName);
    }

    /// <summary>Looks at the SQL text itself.</summary>
    internal static class ContentHeuristics
    {
        private static readonly HashSet<string> CreateTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "table", "view", "index", "procedure", "proc", "function", "trigger", "schema", "database", "type", "unique",
            "clustered", "nonclustered", "sequence", "synonym", "or", "temporary", "temp", "global", "local"
        };

        private static readonly HashSet<string> SetTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "nocount", "identity_insert", "ansi_nulls", "quoted_identifier", "xact_abort", "transaction", "rowcount", "dateformat", "language", "implicit_transactions"
        };

        private static readonly HashSet<string> EvidenceWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "select", "from", "where", "join", "having", "union", "insert", "values", "update", "delete", "exists", "between", "inner", "outer"
        };

        /// <summary>
        /// True when the text already begins like a SQL statement ("SELECT ", "INSERT INTO", "UPDATE x SET"...).
        /// Used for names that are only *possibly* SQL (e.g. "query"). Lenient: the user may still be typing.
        /// </summary>
        public static bool StartsLikeStatement(string text, List<SqlToken> tokens)
        {
            var sig = Significant(tokens);
            if (sig.Count == 0) return false;
            if (!sig[0].Kind.Equals(TokenKind.Word)) return false;
            if (EndsLikeSentence(text, sig)) return false;

            string first = sig[0].Text(text).ToLowerInvariant();
            string second = sig.Count > 1 && sig[1].Kind == TokenKind.Word ? sig[1].Text(text).ToLowerInvariant() : null;
            bool typing = sig.Count == 1; // just the verb so far (user hasn't typed more)

            switch (first)
            {
                case "select":
                    return true;
                case "insert":
                    return typing || second == "into" || second == "ignore" || second == "or";
                case "update":
                    return typing || sig.Count >= 2 && HasWord(text, sig, "set") || sig.Count == 2;
                case "delete":
                    return typing || second == "from" || sig.Count == 2;
                case "merge":
                    return typing || second == "into" || sig.Count == 2;
                case "with":
                    return sig.Count > 1 && HasWord(text, sig, "as");
                case "exec":
                case "execute":
                    return true;
                case "create":
                case "alter":
                case "drop":
                    return second != null && CreateTargets.Contains(second);
                case "truncate":
                    return second == "table";
                case "declare":
                    return sig.Count > 1 && sig[1].Kind == TokenKind.Variable;
                case "set":
                    return sig.Count > 1 && (sig[1].Kind == TokenKind.Variable || second != null && SetTargets.Contains(second));
                case "if":
                    return second == "exists" || second == "not";
                default:
                    return false;
            }
        }

        /// <summary>
        /// Stricter test for strings that carry no hint at all (no "sql" variable, no known API). Requires the text
        /// to look like a complete statement so that prose such as "Select an item from the list." is left alone.
        /// </summary>
        public static bool LooksLikeCompleteSql(string text, List<SqlToken> tokens)
        {
            var sig = Significant(tokens);
            if (sig.Count < 3) return false;
            if (!StartsLikeStatement(text, tokens)) return false;

            string first = sig[0].Text(text).ToLowerInvariant();
            switch (first)
            {
                case "select":
                {
                    int fromIdx = IndexOfWord(text, sig, "from");
                    var second = sig[1];
                    string s = second.Kind == TokenKind.Word ? second.Text(text).ToLowerInvariant() : "";
                    bool obviousList = second.Kind == TokenKind.Operator && text[second.Start] == '*' ||
                                       s == "top" || s == "distinct" || s == "count" || s == "case" ||
                                       second.Kind == TokenKind.Variable || second.Kind == TokenKind.Number;
                    if (fromIdx < 0) return obviousList || sig.Count >= 2 && sig[1].Kind == TokenKind.Word && sig.Count > 2 && sig[2].IsOp(text, '(');
                    return !LooksLikeProse(text, sig, 1, fromIdx);
                }
                case "insert": return HasWord(text, sig, "into") && (HasWord(text, sig, "values") || HasWord(text, sig, "select"));
                case "update": return HasWord(text, sig, "set");
                case "delete": return HasWord(text, sig, "from");
                case "merge": return HasWord(text, sig, "using");
                default: return true;
            }
        }

        /// <summary>Number of distinct "clause" words (select, from, where, join...). Used by the loose mode.</summary>
        public static int EvidenceScore(string text, List<SqlToken> tokens)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in tokens)
                if (t.Kind == TokenKind.Word)
                {
                    string w = t.Text(text);
                    if (EvidenceWords.Contains(w)) seen.Add(w);
                }
            for (int i = 0; i + 1 < tokens.Count; i++)
                if ((tokens[i].IsWord(text, "order") || tokens[i].IsWord(text, "group")) && tokens[i + 1].IsWord(text, "by"))
                    seen.Add(tokens[i].Text(text) + " by");
            return seen.Count;
        }

        private static bool LooksLikeProse(string text, List<SqlToken> sig, int from, int to)
        {
            // Two or more plain identifier-looking words in a row inside the select list ("an item") is prose.
            int run = 0;
            for (int i = from; i < to; i++)
            {
                var t = sig[i];
                bool plain = t.Kind == TokenKind.Word && !SqlVocabulary.Keywords.Contains(t.Text(text)) &&
                             !SqlVocabulary.Operators.Contains(t.Text(text)) && !SqlVocabulary.DataTypes.Contains(t.Text(text));
                run = plain ? run + 1 : 0;
                if (run >= 2) return true;
            }
            return false;
        }

        private static bool EndsLikeSentence(string text, List<SqlToken> sig)
        {
            var last = sig[sig.Count - 1];
            if (last.Kind != TokenKind.Operator) return false;
            char c = text[last.Start];
            return c == '.' || c == '!' || c == ':';
        }

        private static List<SqlToken> Significant(List<SqlToken> tokens) =>
            tokens.Where(t => t.Kind != TokenKind.Comment).ToList();

        private static bool HasWord(string text, List<SqlToken> sig, string word) => IndexOfWord(text, sig, word) >= 0;

        private static int IndexOfWord(string text, List<SqlToken> sig, string word)
        {
            for (int i = 0; i < sig.Count; i++) if (sig[i].IsWord(text, word)) return i;
            return -1;
        }
    }
}
