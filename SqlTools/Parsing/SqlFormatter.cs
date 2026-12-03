using SqlTools.Detection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Dom = Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlTools.Parsing
{
    internal sealed class FormatSettings
    {
        public bool UppercaseFunctions = true;
        public bool IncludeSemicolons = false;
        public int Indent = 4;
    }

    internal sealed class FormatOutcome
    {
        public string Content;          // the new text between the quotes
        public string Error;
        public bool Ok => Content != null;
    }

    internal static class SqlFormatter
    {
        private static readonly Regex Marker = new Regex(@"__sqlh(\d+)__", RegexOptions.Compiled);

        /// <param name="content">the text between the quotes, as in the editor</param>
        /// <param name="contentStart">its editor position (holes carry editor positions)</param>
        /// <param name="baseIndent">whitespace in front of the line the string starts on (used for verbatim strings)</param>
        public static FormatOutcome Format(string content, int contentStart, FormatStyle style, bool interpolated,
                                           IReadOnlyList<SqlHole> holes, string baseIndent, string newline, FormatSettings s)
        {
            try { return FormatCore(content, contentStart, style, interpolated, holes, baseIndent, newline, s); }
            catch (Exception ex) when (ex is IOException or TypeLoadException or BadImageFormatException or TypeInitializationException)
            {
                return Fail("The T-SQL parser (ScriptDom) could not be loaded: " + ex.Message);
            }
        }

        private static FormatOutcome Fail(string error) => new FormatOutcome { Error = error };

        private static FormatOutcome FormatCore(string content, int contentStart, FormatStyle style, bool interpolated,
                                                IReadOnlyList<SqlHole> holes, string baseIndent, string newline, FormatSettings s)
        {
            if (holes.Any(h => h.Count != 1 || h.SourceStart < 0))
                return Fail("The string has parts that are not plain {interpolations}; nothing was changed.");

            // 1. the real SQL: C# escapes undone, every {hole} replaced by a marker name
            var originals = new List<string>();
            var ordered = holes.OrderBy(h => h.SourceStart).ToList();
            var sql = new StringBuilder();
            int i = 0, hi = 0;
            while (i < content.Length)
            {
                if (hi < ordered.Count && contentStart + i == ordered[hi].SourceStart)
                {
                    var h = ordered[hi++];
                    originals.Add(content.Substring(h.SourceStart - contentStart, h.SourceLength));
                    sql.Append("__sqlh").Append(originals.Count - 1).Append("__");
                    i += h.SourceLength;
                    continue;
                }
                char c = content[i];
                if (style == FormatStyle.Verbatim && c == '"' && i + 1 < content.Length && content[i + 1] == '"') { sql.Append('"'); i += 2; continue; }
                if (style == FormatStyle.Verbatim && interpolated && (c == '{' || c == '}') && i + 1 < content.Length && content[i + 1] == c) { sql.Append(c); i += 2; continue; }
                sql.Append(c);
                i++;
            }
            string text = sql.ToString();

            if (SqlLexer.Tokenize(text, true).Any(t => t.Kind == TokenKind.Comment))
                return Fail("The SQL contains comments. The formatter would drop them, so nothing was changed.");

            // 2. parse
            var parser = new Dom.TSql160Parser(true);
            IList<Dom.ParseError> errors;
            Dom.TSqlFragment fragment;
            using (var reader = new StringReader(text)) fragment = parser.Parse(reader, out errors);
            if (errors.Count > 0)
                return Fail("Cannot format, the SQL does not parse: " + errors[0].Message + " (line " + errors[0].Line + ")");

            // 3. generate
            var generator = new Dom.Sql160ScriptGenerator(new Dom.SqlScriptGeneratorOptions
            {
                KeywordCasing = Dom.KeywordCasing.Uppercase,
                IncludeSemicolons = s.IncludeSemicolons,
                IndentationSize = s.Indent,
                AlignClauseBodies = false,
                AsKeywordOnOwnLine = false,
                MultilineSelectElementsList = true,
                MultilineWherePredicatesList = true,
                NewLineBeforeFromClause = true,
                NewLineBeforeWhereClause = true,
                NewLineBeforeJoinClause = true,
                NewLineBeforeGroupByClause = true,
                NewLineBeforeHavingClause = true,
                NewLineBeforeOrderByClause = true
            });
            string formatted;
            generator.GenerateScript(fragment, out formatted);

            // 4. the result must parse again
            using (var reader = new StringReader(formatted)) parser.Parse(reader, out errors);
            if (errors.Count > 0) return Fail("The formatter produced SQL that does not parse; nothing was changed.");
            if (Marker.Matches(formatted).Count != originals.Count) return Fail("A {hole} would have been lost; nothing was changed.");

            if (s.UppercaseFunctions) formatted = UppercaseFunctions(formatted);

            // 5. back to C#: escapes first, then the original {holes}
            if (style == FormatStyle.Verbatim)
            {
                formatted = formatted.Replace("\"", "\"\"");
                if (interpolated) formatted = formatted.Replace("{", "{{").Replace("}", "}}");
            }
            formatted = Marker.Replace(formatted, m => originals[int.Parse(m.Groups[1].Value)]);

            // 6. layout
            string closeIndent, bodyIndent;
            if (style == FormatStyle.Raw)
            {
                // raw string: every line must start with the whitespace in front of the closing """
                if (!Regex.IsMatch(content, @"^[ \t]*\r?\n")) return Fail("Only multi-line raw strings (text starts on the line after the quotes) can be formatted.");
                closeIndent = content.Substring(content.LastIndexOf('\n') + 1);
                if (closeIndent.Trim().Length > 0) return Fail("The closing quotes of the raw string must be on their own line.");
                bodyIndent = closeIndent;
            }
            else
            {
                closeIndent = baseIndent;
                bodyIndent = baseIndent + "    ";
            }

            var result = new StringBuilder();
            result.Append(newline);
            foreach (var line in formatted.Trim().Replace("\r\n", "\n").Split('\n'))
            {
                if (line.Trim().Length > 0) result.Append(bodyIndent).Append(line.TrimEnd());
                result.Append(newline);
            }
            result.Append(closeIndent);
            return new FormatOutcome { Content = result.ToString() };
        }

        private static string UppercaseFunctions(string sql)
        {
            var toks = SqlLexer.Tokenize(sql, true);
            var sb = new StringBuilder(sql);
            for (int i = 0; i < toks.Count; i++)
            {
                var t = toks[i];
                if (t.Kind != TokenKind.Word || !SqlVocabulary.Functions.Contains(t.Text(sql))) continue;
                if (i + 1 >= toks.Count || !toks[i + 1].IsOp(sql, '(')) continue;
                if (i > 0 && toks[i - 1].IsOp(sql, '.')) continue;          // dbo.fn_x( / x.count( are user names
                for (int k = t.Start; k < t.End; k++) sb[k] = char.ToUpperInvariant(sb[k]);
            }
            return sb.ToString();
        }
    }
}