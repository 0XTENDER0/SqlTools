using SqlTools.Schema;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlTools.Parsing
{
    /// <summary>A C# helper that turns a value into a safe SQL literal, e.g. mn.sql_str(x) or mn.sql_num(id).</summary>
    internal sealed class ValueWrapper
    {
        /// <summary>As written in the options: "mn.sql_str".</summary>
        public string FullName;
        /// <summary>Last segment, used for matching: "sql_str".</summary>
        public string ShortName;
        public ValueKind Kind;
    }

    internal sealed class HoleCheckSettings
    {
        public bool Enabled = true;
        /// <summary>Warn about values pasted into SQL without one of the wrappers.</summary>
        public bool WarnUnwrapped = true;
        /// <summary>Compare the wrapper (text / number / date) with the column it is compared to or inserted into.</summary>
        public bool CheckTypes = true;
        public List<ValueWrapper> Wrappers = new List<ValueWrapper>();
        /// <summary>Expressions that are fine anywhere (constants, not user input). A trailing * matches a prefix.</summary>
        public List<string> SafeExpressions = new List<string>();

        public const string DefaultWrappers =
            "mn.sql_str=text;mn.sql_num=number;mn.sql_float=number;mn.sql_date=date;mn.sql_time=date;" +
            "mn.sql_bool=number;mn.sql_fk=number;mn.sql_guid=text;mn.sql_check=identifier;mn.sql_in=list;mn.sql_val=";
        public const string DefaultSafeExpressions = "Globals.databasename";

        public static HoleCheckSettings Parse(string wrappers, string safeExpressions)
        {
            var s = new HoleCheckSettings();
            foreach (var entry in Split(wrappers ?? DefaultWrappers))
            {
                int eq = entry.IndexOf('=');
                string name = (eq >= 0 ? entry.Substring(0, eq) : entry).Trim();
                string kind = eq >= 0 ? entry.Substring(eq + 1).Trim().ToLowerInvariant() : "";
                if (name.Length == 0) continue;
                int dot = name.LastIndexOf('.');
                s.Wrappers.Add(new ValueWrapper
                {
                    FullName = name,
                    ShortName = dot >= 0 ? name.Substring(dot + 1) : name,
                    Kind = kind is "text" or "string" or "str" ? ValueKind.Text
                     : kind is "number" or "num" or "int" or "decimal" ? ValueKind.Number
                     : kind is "date" or "datetime" or "time" ? ValueKind.Date
                     : kind is "identifier" or "ident" or "name" ? ValueKind.Identifier
                     : kind is "list" or "in" ? ValueKind.List
                     : ValueKind.Unknown
                });
            }
            foreach (var e in Split(safeExpressions ?? DefaultSafeExpressions)) s.SafeExpressions.Add(SqlModel.NormalizeExpression(e));
            return s;
        }

        private static IEnumerable<string> Split(string list) =>
            list.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0);

        public ValueWrapper FindWrapper(string callee)
        {
            if (string.IsNullOrEmpty(callee)) return null;
            int dot = callee.LastIndexOf('.');
            string shortName = (dot >= 0 ? callee.Substring(dot + 1) : callee).Trim();
            return Wrappers.FirstOrDefault(w => string.Equals(w.ShortName, shortName, StringComparison.OrdinalIgnoreCase));
        }

        public bool IsSafeExpression(string expression)
        {
            string e = SqlModel.NormalizeExpression(expression);
            foreach (var safe in SafeExpressions)
            {
                if (safe.EndsWith("*", StringComparison.Ordinal))
                {
                    if (e.StartsWith(safe.Substring(0, safe.Length - 1), StringComparison.OrdinalIgnoreCase)) return true;
                }
                else if (string.Equals(e, safe, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Checks the C# values that are interpolated into a SQL string: values pasted in without escaping, wrappers that
    /// would quote twice, and a text wrapper feeding a number column (or the other way round).
    /// Only values in a clear value position are judged: after = &lt; &gt; LIKE, inside IN (...) and VALUES (...), and so on.
    /// Table, schema and database names are never flagged.
    /// </summary>
    internal static class SqlHoleChecks
    {
        private enum HolePos { Unknown, Identifier, Value }

        private static HashSet<string> Set(params string[] words) => new HashSet<string>(words, StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> IdentifierIntroducers = Set(
            "from", "join", "update", "into", "table", "exec", "execute", "using", "by", "view", "proc", "procedure", "function", "trigger", "index", "schema", "database");

        private static readonly HashSet<string> ValueIntroducers = Set("like", "between", "top", "offset", "fetch", "limit", "then", "else");

        private const string ComparisonChars = "=<>!";
        private const string ValueOperatorChars = "=<>!+-*/%";

        public static List<SqlDiagnostic> Check(SqlModel model, DbSchema schema, HoleCheckSettings settings)
        {
            var result = new List<SqlDiagnostic>();
            if (settings == null || !settings.Enabled || model.Holes.Count == 0) return result;

            var toks = model.Tokens;
            string text = model.Text;
            foreach (var hole in model.Holes)
            {
                if (hole.Count != 1 || hole.BufferStart < 0 || string.IsNullOrEmpty(hole.Expression)) continue;

                int ti = -1;
                bool inString = false;
                for (int i = 0; i < toks.Count; i++)
                {
                    var t = toks[i];
                    if (t.Kind == TokenKind.Placeholder && t.Start == hole.Offset) { ti = i; break; }
                    if (t.Kind == TokenKind.String && t.Start < hole.Offset && hole.Offset < t.End) { ti = i; inString = true; break; }
                }
                if (ti < 0) continue;

                var wrapper = hole.Shape == HoleShape.Invocation ? settings.FindWrapper(hole.Callee) : null;
                bool safe = IsAcceptable(hole, settings);
                string shown = Shorten(hole.Expression);

                if (inString)
                {
                    if (wrapper != null)
                    {
                        if (wrapper.Kind is ValueKind.Text or ValueKind.Date)
                            result.Add(Make(hole, wrapper.FullName + " already produces a complete, escaped SQL literal; inside quotes it ends up wrapped twice. Remove the surrounding quotes."));
                    }
                    else if (!safe && settings.WarnUnwrapped)
                    {
                        result.Add(Make(hole, "'" + shown + "' is pasted into a quoted SQL string without escaping: a quote character in the value breaks the statement (or injects SQL). " +
                                              "Use " + WrapperList(Candidates(settings, ValueKind.Unknown)) + " outside the quotes."));
                    }
                    continue;
                }

                if (Classify(model, ti) != HolePos.Value) continue;

                // sql_in already returns "(a,b,c)"
                if (wrapper != null && wrapper.Kind == ValueKind.List && ti > 0 && toks[ti - 1].IsOp(text, '('))
                {
                    result.Add(Make(hole, wrapper.FullName + " already adds the parentheses; remove the ( ) around it."));
                    continue;
                }

                DbColumn column = null; DbTable columnTable = null;
                if (schema != null) column = FindColumnFor(model, schema, ti, out columnTable);
                var columnKind = column == null ? ValueKind.Unknown : SqlTypes.KindOf(column.Type);

                if (wrapper == null)
                {
                    if (safe || !settings.WarnUnwrapped) continue;
                    var candidates = Candidates(settings, columnKind);
                    var d = Make(hole, "'" + shown + "' is put into the SQL as-is. Wrap it (" + WrapperList(candidates) + ") so the value is escaped.");
                    foreach (var w in candidates)
                        d.Fixes.Add(new SqlFix
                        {
                            Title = "Wrap in " + w.FullName + "(…)",
                            InBuffer = true,
                            Start = hole.BufferStart,
                            Length = hole.BufferLength,
                            Text = w.FullName + "(" + hole.Expression + ")"
                        });
                    result.Add(d);
                    continue;
                }

                if (settings.CheckTypes && wrapper.Kind != ValueKind.Unknown && columnKind != ValueKind.Unknown && Mismatch(wrapper.Kind, columnKind))
                {
                    var d = Make(hole, wrapper.FullName + " produces " + Describe(wrapper.Kind) + ", but '" + columnTable.FullName + "." + column.Name + "' is " + column.Type + ".");
                    var better = settings.Wrappers.FirstOrDefault(w => w.Kind == columnKind);
                    if (better != null && hole.CalleeStart >= 0)
                        d.Fixes.Add(new SqlFix { Title = "Use " + better.FullName + " instead", InBuffer = true, Start = hole.CalleeStart, Length = hole.CalleeLength, Text = better.FullName });
                    result.Add(d);
                }
            }
            return result;
        }
        internal static bool IsValueSlot(SqlModel m, int ti) => Classify(m, ti) == HolePos.Value;
        /// <summary>Literal, wrapper call, enum/int cast, or a ternary whose every branch is one of those.</summary>
        private static bool IsAcceptable(SqlHole h, HoleCheckSettings s)
        {
            return h.Shape switch
            {
                HoleShape.SafeLiteral => true,
                HoleShape.Invocation => s.FindWrapper(h.Callee) != null || s.IsSafeExpression(h.Expression),
                HoleShape.Conditional => h.Branches.Count > 0 && h.Branches.All(b => IsAcceptable(b, s)),
                _ => s.IsSafeExpression(h.Expression),
            };
        }

        private static List<ValueWrapper> Candidates(HoleCheckSettings s, ValueKind kind)
        {
            var all = s.Wrappers.Where(w => w.Kind is ValueKind.Text or ValueKind.Number or ValueKind.Date).ToList();
            var fit = kind == ValueKind.Unknown ? all : all.Where(w => w.Kind == kind).ToList();
            return fit.Count > 0 ? fit : all;
        }

        private static string WrapperList(List<ValueWrapper> w) =>
            w.Count == 0 ? "a value wrapper" : string.Join(" / ", w.Select(x => x.FullName));

        private static SqlDiagnostic Make(SqlHole hole, string message) => new SqlDiagnostic
        {
            Start = hole.Offset,
            Length = 1,
            Message = message,
            BufferStart = hole.BufferStart,
            BufferLength = hole.BufferLength
        };

        private static bool Mismatch(ValueKind wrapper, ValueKind column) =>
            (wrapper == ValueKind.Text && column == ValueKind.Number) ||
            (wrapper == ValueKind.Number && (column == ValueKind.Text || column == ValueKind.Date)) ||
            (wrapper == ValueKind.Date && column == ValueKind.Number);

        private static string Describe(ValueKind kind) => kind == ValueKind.Text ? "a text literal" : kind == ValueKind.Number ? "a number" : "a date literal";
        private static string Shorten(string expression)
        {
            string e = expression.Replace("\r", " ").Replace("\n", " ");
            return e.Length <= 40 ? e : e.Substring(0, 37) + "...";
        }

        // ------------------------------------------------------------------------------------------------
        // Where is the hole?
        // ------------------------------------------------------------------------------------------------

        private static HolePos Classify(SqlModel m, int ti)
        {
            var toks = m.Tokens;
            string text = m.Text;
            int n = toks.Count;
            var t = toks[ti];
            bool hasPrev = ti > 0;
            var prev = hasPrev ? toks[ti - 1] : default(SqlToken);

            // part of a bigger name: Users_{x}, {x}_id
            if (hasPrev && prev.End == t.Start && (prev.Kind == TokenKind.Word || prev.Kind == TokenKind.QuotedIdentifier || prev.Kind == TokenKind.Number)) return HolePos.Identifier;
            if (ti + 1 < n && toks[ti + 1].Start == t.End && (toks[ti + 1].Kind == TokenKind.Word || toks[ti + 1].Kind == TokenKind.QuotedIdentifier || toks[ti + 1].Kind == TokenKind.Number)) return HolePos.Identifier;
            if (ti + 1 < n && toks[ti + 1].IsOp(text, '.')) return HolePos.Identifier;                  // {db}.dbo.Table
            if (hasPrev && prev.IsOp(text, '.')) return HolePos.Identifier;                             // dbo.{table}

            if (hasPrev && prev.Kind == TokenKind.Word)
            {
                string w = prev.Text(text);
                if (IdentifierIntroducers.Contains(w)) return HolePos.Identifier;
                if (ValueIntroducers.Contains(w)) return HolePos.Value;
                if (prev.IsWord(text, "and") && InBetween(m, ti)) return HolePos.Value;
            }

            if (hasPrev && prev.Kind == TokenKind.Operator)
            {
                char c = text[prev.Start];
                if (ValueOperatorChars.IndexOf(c) >= 0) return HolePos.Value;
                if (c == '(')
                {
                    string opener = ti >= 2 && toks[ti - 2].Kind == TokenKind.Word ? toks[ti - 2].Text(text) : null;
                    if (opener != null && (opener.Equals("in", StringComparison.OrdinalIgnoreCase) || opener.Equals("values", StringComparison.OrdinalIgnoreCase))) return HolePos.Value;
                }
                else if (c == ',')
                {
                    int open = EnclosingOpen(m, ti);
                    if (open >= 0)
                    {
                        string opener = open >= 1 && toks[open - 1].Kind == TokenKind.Word ? toks[open - 1].Text(text) : null;
                        if (opener != null && opener.Equals("in", StringComparison.OrdinalIgnoreCase)) return HolePos.Value;
                        if (IsValuesRow(m, open)) return HolePos.Value;
                    }
                }
            }

            // {x} = column
            if (ti + 1 < n && toks[ti + 1].Kind == TokenKind.Operator && toks[ti + 1].Length == 1 && ComparisonChars.IndexOf(text[toks[ti + 1].Start]) >= 0) return HolePos.Value;
            return HolePos.Unknown;
        }

        /// <summary>BETWEEN {a} AND {b}: is the AND before this hole the one that belongs to a BETWEEN?</summary>
        private static bool InBetween(SqlModel m, int ti)
        {
            var toks = m.Tokens;
            for (int j = ti - 2; j >= 0 && j >= ti - 6; j--)
            {
                if (toks[j].IsWord(m.Text, "between")) return true;
                if (toks[j].IsWord(m.Text, "and") || toks[j].IsWord(m.Text, "or") || toks[j].IsWord(m.Text, "where")) return false;
            }
            return false;
        }

        private static int EnclosingOpen(SqlModel m, int ti)
        {
            var toks = m.Tokens;
            int depth = 0;
            for (int k = ti - 1; k >= 0; k--)
            {
                if (toks[k].IsOp(m.Text, ')')) depth++;
                else if (toks[k].IsOp(m.Text, '(')) { if (depth == 0) return k; depth--; }
            }
            return -1;
        }

        /// <summary>Is the "(" at <paramref name="open"/> the start of a row in VALUES (...), (...)?</summary>
        private static bool IsValuesRow(SqlModel m, int open)
        {
            var toks = m.Tokens;
            int j = open - 1;
            while (j >= 0)
            {
                if (toks[j].IsWord(m.Text, "values")) return true;
                if (!toks[j].IsOp(m.Text, ',')) return false;
                j--;                                                   // the comma between two rows...
                if (j < 0 || !toks[j].IsOp(m.Text, ')')) return false;
                int depth = 0;                                         // ...then jump to the "(" of the previous row
                for (; j >= 0; j--)
                {
                    if (toks[j].IsOp(m.Text, ')')) depth++;
                    else if (toks[j].IsOp(m.Text, '(') && --depth == 0) break;
                }
                j--;
            }
            return false;
        }

        // ------------------------------------------------------------------------------------------------
        // Which column does the value go with?
        // ------------------------------------------------------------------------------------------------

        private static DbColumn FindColumnFor(SqlModel m, DbSchema schema, int ti, out DbTable table)
        {
            table = null;
            var toks = m.Tokens;
            string text = m.Text;
            int n = toks.Count;

            // column IN ({x})
            int j = ti - 1;
            if (j >= 1 && toks[j].IsOp(text, '(') && toks[j - 1].IsWord(text, "in"))
            {
                j -= 2;
                if (j >= 0 && toks[j].IsWord(text, "not")) j--;
                var viaIn = ColumnResolver.Resolve(m, schema, j, out table);
                if (viaIn != null) return viaIn;
            }

            // column = {x}   column <> {x}   column LIKE {x}   column NOT LIKE {x}
            j = ti - 1;
            bool sawOp = false;
            while (j >= 0 && toks[j].Kind == TokenKind.Operator && toks[j].Length == 1 && ComparisonChars.IndexOf(text[toks[j].Start]) >= 0) { j--; sawOp = true; }
            if (!sawOp && j >= 0 && toks[j].IsWord(text, "like"))
            {
                j--; sawOp = true;
                if (j >= 0 && toks[j].IsWord(text, "not")) j--;
            }
            if (sawOp && j >= 0)
            {
                var col = ColumnResolver.Resolve(m, schema, j, out table);
                if (col != null) return col;
            }

            // {x} = column
            j = ti + 1;
            sawOp = false;
            while (j < n && toks[j].Kind == TokenKind.Operator && toks[j].Length == 1 && ComparisonChars.IndexOf(text[toks[j].Start]) >= 0) { j++; sawOp = true; }
            if (sawOp && j < n)
            {
                if (j + 1 < n && toks[j + 1].IsOp(text, '.')) j += 2;
                var col = ColumnResolver.Resolve(m, schema, j, out table);
                if (col != null) return col;
            }

            return ValuesColumn(m, schema, ti, out table);
        }

        /// <summary>INSERT INTO t (a, b) VALUES ({x}, {y}): the column at the same position as the value.</summary>
        private static DbColumn ValuesColumn(SqlModel m, DbSchema schema, int ti, out DbTable table)
        {
            table = null;
            var toks = m.Tokens;
            string text = m.Text;
            int n = toks.Count;

            int open = EnclosingOpen(m, ti);
            if (open < 0 || !IsValuesRow(m, open)) return null;

            // the value must stand alone between the separators
            if (!(toks[ti - 1].IsOp(text, '(') || toks[ti - 1].IsOp(text, ','))) return null;
            if (ti + 1 >= n || !(toks[ti + 1].IsOp(text, ',') || toks[ti + 1].IsOp(text, ')'))) return null;

            int index = 0, depth = 0;
            for (int k = open + 1; k < ti; k++)
            {
                if (toks[k].IsOp(text, '(')) depth++;
                else if (toks[k].IsOp(text, ')')) depth--;
                else if (depth == 0 && toks[k].IsOp(text, ',')) index++;
            }

            var scope = m.ScopeAt(toks[ti].Start);
            if (scope == null || scope.InsertTarget == null || scope.InsertListStart < 0) return null;

            var names = new List<string>();
            foreach (var tk in toks)
                if (tk.Start > scope.InsertListStart && tk.Start < scope.InsertListEnd &&
                    (tk.Kind == TokenKind.Word || tk.Kind == TokenKind.QuotedIdentifier))
                    names.Add(SqlModel.StripQuotes(tk.Text(text), m.RawQuotes));
            if (index >= names.Count) return null;

            table = m.Resolve(scope.InsertTarget, schema);
            var col = table?.FindColumn(names[index]);
            if (col == null) table = null;
            return col;
        }
    }
}
