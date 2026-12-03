using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Dom = Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlTools.Parsing
{
    /// <summary>T-SQL syntax errors via ScriptDom. All ScriptDom types live in FirstError so a missing or conflicting DLL only switches the feature off.</summary>
    internal static class SqlSyntaxChecker
    {
        private sealed class FirstParseError { public int Offset; public string Message; }

        // prepared text -> first error (null = clean). The same string is asked for on every scroll and hover.
        private static readonly Dictionary<string, FirstParseError> Cache = new Dictionary<string, FirstParseError>();
        private const int CacheLimit = 2000;
        private static volatile bool _unavailable;

        public static List<SqlDiagnostic> Check(SqlModel m)
        {
            var result = new List<SqlDiagnostic>();
            if (_unavailable || m.Tokens.Count == 0 || UsesOtherDialect(m)) return result;

            string prepared = Prepare(m);
            FirstParseError error;
            bool known;
            lock (Cache) known = Cache.TryGetValue(prepared, out error);
            if (!known)
            {
                try { error = FirstError(prepared); }
                catch (Exception ex) when (IsLoadFailure(ex)) { _unavailable = true; return result; }
                lock (Cache)
                {
                    if (Cache.Count >= CacheLimit) Cache.Clear();
                    Cache[prepared] = error;
                }
            }
            if (error == null) return result;

            var toks = m.Tokens;
            int off = Math.Max(0, Math.Min(error.Offset, m.Text.Length));

            // the token the error points at (or the last one before it)
            SqlToken hit = toks[0];
            foreach (var t in toks)
            {
                if (t.Start > off) break;
                hit = t;
            }

            // errors at or right after a {hole} may just be a SQL fragment we cannot see
            for (int i = 0; i < toks.Count; i++)
            {
                if (toks[i].Kind != TokenKind.Placeholder) continue;
                if (hit.Start == toks[i].Start) return result;
                if (i + 1 < toks.Count && hit.Start == toks[i + 1].Start) return result;
            }

            result.Add(new SqlDiagnostic
            {
                Start = hit.Start,
                Length = Math.Max(1, hit.Length),
                Message = "T-SQL syntax: " + error.Message,
                IsSyntax = true
            });
            return result;
        }

        // ---------------------------------------------------------------------------------------------

        private static bool UsesOtherDialect(SqlModel m)
        {
            string text = m.Text;
            if (text.IndexOf('`') >= 0 || text.IndexOf("::", StringComparison.Ordinal) >= 0) return true;
            foreach (var t in m.Tokens)
            {
                if (t.Kind == TokenKind.Variable && (text[t.Start] == ':' || text[t.Start] == '$' || text[t.Start] == '?')) return true;
                if (t.Kind == TokenKind.Word && (t.IsWord(text, "limit") || t.IsWord(text, "ilike") || t.IsWord(text, "returning"))) return true;
            }
            return false;
        }

        /// <summary>Same length as the original, so offsets stay valid.</summary>
        internal static string Prepare(SqlModel m)
        {
            var chars = m.Text.ToCharArray();
            var toks = m.Tokens;
            for (int i = 0; i < toks.Count; i++)
            {
                var t = toks[i];
                if (t.Kind == TokenKind.Placeholder)
                {
                    chars[t.Start] = SqlHoleChecks.IsValueSlot(m, i) ? '0' : 'x';
                    for (int k = 1; k < t.Length; k++) chars[t.Start + k] = ' ';
                }
                else if (t.Kind == TokenKind.QuotedIdentifier && !m.RawQuotes && t.Length >= 4 &&
                         chars[t.Start] == '"' && chars[t.Start + 1] == '"' && chars[t.End - 1] == '"' && chars[t.End - 2] == '"')
                {
                    chars[t.Start] = ' ';          // ""Name"" (C# escaped)  ->   "Name"
                    chars[t.End - 1] = ' ';
                }
                else if (t.Kind == TokenKind.Word && t.IsWord(m.Text, "go") && AloneOnLine(m.Text, t))
                {
                    for (int k = 0; k < t.Length; k++) chars[t.Start + k] = ' ';
                }
            }
            for (int i = 0; i < chars.Length; i++)
                if (chars[i] == SqlLexer.Hole) chars[i] = 'x';       // holes inside '...' literals
            return new string(chars);
        }

        private static bool AloneOnLine(string s, SqlToken t)
        {
            int a = t.Start - 1;
            while (a >= 0 && (s[a] == ' ' || s[a] == '\t')) a--;
            int b = t.End;
            while (b < s.Length && (s[b] == ' ' || s[b] == '\t')) b++;
            return (a < 0 || s[a] == '\n' || s[a] == '\r') && (b >= s.Length || s[b] == '\n' || s[b] == '\r');
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static FirstParseError FirstError(string sql)
        {
            var parser = new Dom.TSql160Parser(true);        // QUOTED_IDENTIFIER ON: "Name" is an identifier
            IList<Dom.ParseError> errors;
            using (var reader = new StringReader(sql)) parser.Parse(reader, out errors);
            if (errors == null || errors.Count == 0) return null;
            var e = errors.OrderBy(x => x.Offset).First();
            return new FirstParseError { Offset = e.Offset, Message = e.Message };
        }

        private static bool IsLoadFailure(Exception ex) =>
            ex is FileNotFoundException or FileLoadException or TypeLoadException or
            BadImageFormatException or TypeInitializationException;
    }
}