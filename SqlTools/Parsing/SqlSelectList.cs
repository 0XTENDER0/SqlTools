using System;
using System.Collections.Generic;
using System.Linq;
using SqlTools.Schema;

namespace SqlTools.Parsing
{
    /// <summary>One comma-separated entry of a select list, as a token range [First, Last).</summary>
    internal sealed class SelectItem
    {
        public int First;
        public int Last;
        /// <summary>The column name the item produces, or null for an unnamed expression.</summary>
        public string Name;
        /// <summary>Token index that supplies <see cref="Name"/> (alias or column name), -1 when unnamed.</summary>
        public int NameToken = -1;
        /// <summary>Name was introduced by the select list (AS x / "expr x" / "x = expr"), not copied from a column.</summary>
        public bool IsAlias;
        /// <summary>[First, ExprEnd) is the expression part (without the alias).</summary>
        public int ExprEnd;
        public bool IsStar;
        public string StarQualifier;
        /// <summary>A lone {hole}: could expand to any number of columns.</summary>
        public bool IsDynamic;
        /// <summary>Set when the expression is just a column reference: [qualifier.]name.</summary>
        public string RefName;
        public string RefQualifier;
    }

    /// <summary>
    /// Reads "SELECT a, u.b AS c, d e, * FROM ..." far enough to know which columns it produces. That is what lets
    /// "(SELECT * FROM t WHERE ...) x" and CTEs offer and check columns like a real table.
    /// </summary>
    internal static class SqlSelectList
    {
        // Depth-0 words that end a select list.
        private static readonly HashSet<string> ListEnd = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "from", "into", "where", "group", "having", "order", "union", "except", "intersect", "for", "option", "offset", "fetch", "limit"
        };

        public static int MatchParen(SqlModel m, int open)
        {
            var toks = m.Tokens;
            int depth = 0;
            for (int k = open; k < toks.Count; k++)
            {
                if (toks[k].IsOp(m.Text, '(')) depth++;
                else if (toks[k].IsOp(m.Text, ')') && --depth == 0) return k;
            }
            return -1;
        }

        private static bool IsNameTok(SqlModel m, int idx) =>
            idx >= 0 && idx < m.Tokens.Count && (m.Tokens[idx].Kind == TokenKind.Word || m.Tokens[idx].Kind == TokenKind.QuotedIdentifier);

        private static bool IsOp(SqlModel m, int idx, char c) => idx >= 0 && idx < m.Tokens.Count && m.Tokens[idx].IsOp(m.Text, c);

        private static string NameOf(SqlModel m, int idx) => SqlModel.StripQuotes(m.Tokens[idx].Text(m.Text), m.RawQuotes);

        /// <summary>Items of the select list that starts after the SELECT word at <paramref name="selectIdx"/>.</summary>
        public static List<SelectItem> ReadItems(SqlModel m, int selectIdx)
        {
            var toks = m.Tokens;
            string text = m.Text;
            int n = toks.Count;
            int i = selectIdx + 1;

            while (i < n && (toks[i].IsWord(text, "distinct") || toks[i].IsWord(text, "all"))) i++;
            if (i < n && toks[i].IsWord(text, "top"))
            {
                i++;
                if (i < n && toks[i].IsOp(text, '(')) { int c = MatchParen(m, i); i = c < 0 ? n : c + 1; }
                else if (i < n) i++;
                if (i < n && toks[i].IsWord(text, "percent")) i++;
                if (i + 1 < n && toks[i].IsWord(text, "with") && toks[i + 1].IsWord(text, "ties")) i += 2;
            }

            var items = new List<SelectItem>();
            int depth = 0, start = i;
            for (; i <= n; i++)
            {
                bool end = i == n;
                if (!end)
                {
                    var t = toks[i];
                    if (t.Kind == TokenKind.Operator)
                    {
                        char c = text[t.Start];
                        if (c == '(') depth++;
                        else if (c == ')') { if (depth == 0) end = true; else depth--; }
                        else if (c == ';' && depth == 0) end = true;
                        else if (c == ',' && depth == 0)
                        {
                            if (i > start) items.Add(Describe(m, start, i));
                            start = i + 1;
                            continue;
                        }
                    }
                    else if (depth == 0 && t.Kind == TokenKind.Word && ListEnd.Contains(t.Text(text))) end = true;
                }
                if (end)
                {
                    if (i > start) items.Add(Describe(m, start, i));
                    break;
                }
            }
            return items;
        }

        private static SelectItem Describe(SqlModel m, int a, int b)
        {
            var toks = m.Tokens;
            string text = m.Text;
            var item = new SelectItem { First = a, Last = b, ExprEnd = b };
            int len = b - a;

            if (len == 1 && toks[a].IsOp(text, '*')) { item.IsStar = true; return item; }
            if (len == 1 && toks[a].Kind == TokenKind.Placeholder) { item.IsDynamic = true; return item; }
            if (len == 3 && IsNameTok(m, a) && IsOp(m, a + 1, '.') && IsOp(m, a + 2, '*'))
            {
                item.IsStar = true;
                item.StarQualifier = NameOf(m, a);
                return item;
            }

            if (len >= 3 && IsNameTok(m, a) && IsOp(m, a + 1, '=') && !IsOp(m, a + 2, '='))
            {
                // T-SQL "alias = expression"
                item.Name = NameOf(m, a);
                item.NameToken = a;
                item.IsAlias = true;
                SetRef(m, item, a + 2, b);
                return item;
            }

            if (len >= 3 && toks[b - 2].IsWord(text, "as") && IsNameTok(m, b - 1))
            {
                item.Name = NameOf(m, b - 1);
                item.NameToken = b - 1;
                item.IsAlias = true;
                item.ExprEnd = b - 2;
            }
            else if (len == 1 && IsNameTok(m, a))
            {
                item.Name = NameOf(m, a);
                item.NameToken = a;
            }
            else if (len == 3 && IsNameTok(m, a) && IsOp(m, a + 1, '.') && IsNameTok(m, a + 2))
            {
                item.Name = NameOf(m, a + 2);
                item.NameToken = a + 2;
            }
            else if (len >= 2 && CanBeImplicitAlias(m, b - 1) && PriorAllowsAlias(m, b - 2))
            {
                item.Name = NameOf(m, b - 1);
                item.NameToken = b - 1;
                item.IsAlias = true;
                item.ExprEnd = b - 1;
            }

            SetRef(m, item, a, item.ExprEnd);
            return item;
        }

        private static void SetRef(SqlModel m, SelectItem item, int a, int end)
        {
            int len = end - a;
            if (len == 1 && IsNameTok(m, a)) item.RefName = NameOf(m, a);
            else if (len == 3 && IsNameTok(m, a) && IsOp(m, a + 1, '.') && IsNameTok(m, a + 2))
            {
                item.RefQualifier = NameOf(m, a);
                item.RefName = NameOf(m, a + 2);
            }
        }

        private static bool CanBeImplicitAlias(SqlModel m, int idx)
        {
            var t = m.Tokens[idx];
            if (t.Kind == TokenKind.QuotedIdentifier) return true;
            if (t.Kind != TokenKind.Word) return false;
            string w = t.Text(m.Text);
            return !SqlVocabulary.Keywords.Contains(w) && !SqlVocabulary.Operators.Contains(w) && !SqlVocabulary.ClauseWords.Contains(w);
        }

        private static bool PriorAllowsAlias(SqlModel m, int idx)
        {
            if (idx < 0) return false;
            var t = m.Tokens[idx];
            if (t.Kind == TokenKind.Operator) return t.IsOp(m.Text, ')');     // COUNT(*) cnt
            if (t.Kind == TokenKind.Variable) return false;
            return true;
        }

        // ------------------------------------------------------------------------------------------------

        /// <summary>
        /// The columns "(SELECT ...)" at token index <paramref name="open"/> produces, as a synthetic table.
        /// Null when it isn't a plain SELECT (VALUES, EXEC...) or is being resolved already (recursive CTE).
        /// </summary>
        public static DbTable Build(SqlModel m, string tableName, string kind, int open, string[] explicitColumns, DbSchema schema)
        {
            var toks = m.Tokens;
            if (open < 0 || open + 1 >= toks.Count || !toks[open].IsOp(m.Text, '(') || !toks[open + 1].IsWord(m.Text, "select")) return null;
            if (!m.Building.Add(open)) return null;
            try
            {
                var inner = m.Scopes.FirstOrDefault(s => !s.IsRoot && s.StartOffset == toks[open].Start);
                var output = Read(m, open + 1, inner, schema);
                var table = new DbTable { Name = tableName, Schema = null, Synthetic = true, SyntheticKind = kind };
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool complete = output.Complete;

                void Add(string name, string type, bool nullable)
                {
                    if (string.IsNullOrEmpty(name) || !seen.Add(name)) return;
                    table.Columns.Add(new DbColumn { Name = name, Type = type ?? "", Nullable = nullable });
                }

                foreach (var c in output.Columns) Add(c.Name, c.Type, c.Nullable);

                if (explicitColumns != null)
                {
                    // WITH c (a, b) AS (...): the list names the columns; types come from the select list by position
                    var computed = table.Columns.ToList();
                    table.Columns.Clear();
                    seen.Clear();
                    for (int i = 0; i < explicitColumns.Length; i++)
                        Add(explicitColumns[i], i < computed.Count ? computed[i].Type : "", true);
                    complete = true;
                }

                table.Partial = !complete;
                return table;
            }
            finally
            {
                m.Building.Remove(open);
            }
        }

        /// <summary>A column a SELECT produces.</summary>
        internal sealed class OutputColumn
        {
            public string Name;
            /// <summary>SQL type when the item is a plain column of a known table; "" for an expression.</summary>
            public string Type = "";
            public bool Nullable = true;
            /// <summary>The name was chosen in the select list (AS x), as opposed to copied from a column.</summary>
            public bool IsAlias;
            /// <summary>Where the name is written (virtual offsets); -1 for columns that came from expanding a *.</summary>
            public int Start = -1;
            public int Length;
            public bool FromStar => Start < 0;
        }

        internal sealed class SelectOutput
        {
            public readonly List<OutputColumn> Columns = new List<OutputColumn>();
            /// <summary>False when part of the list could not be expanded (unknown table behind a *, a {hole} in the list).</summary>
            public bool Complete = true;
        }

        /// <summary>The columns produced by the select list after the SELECT word at <paramref name="selectIdx"/>; <paramref name="scope"/> holds its FROM sources.</summary>
        public static SelectOutput Read(SqlModel m, int selectIdx, SqlScope scope, DbSchema schema)
        {
            var output = new SelectOutput();
            if (scope == null) output.Complete = false;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            DbColumn Lookup(string qualifier, string name)
            {
                if (scope == null) return null;
                if (qualifier != null)
                {
                    var src = SqlModel.FindSource(scope, new[] { qualifier });
                    return m.Resolve(src, schema)?.FindColumn(name);
                }
                foreach (var src in scope.Sources)
                {
                    var c = m.Resolve(src, schema)?.FindColumn(name);
                    if (c != null) return c;
                }
                return null;
            }

            foreach (var item in ReadItems(m, selectIdx))
            {
                if (item.IsDynamic) { output.Complete = false; continue; }

                if (item.IsStar)
                {
                    if (scope == null) { output.Complete = false; continue; }
                    IEnumerable<SqlSource> sources = scope.Sources;
                    if (item.StarQualifier != null)
                    {
                        var one = SqlModel.FindSource(scope, new[] { item.StarQualifier });
                        sources = one == null ? new SqlSource[0] : new[] { one };
                        if (one == null) output.Complete = false;
                    }
                    foreach (var src in sources)
                    {
                        var t = m.Resolve(src, schema);
                        if (t == null || t.Partial) output.Complete = false;
                        if (t == null) continue;
                        foreach (var c in t.Columns)
                            if (seen.Add(c.Name)) output.Columns.Add(new OutputColumn { Name = c.Name, Type = c.Type, Nullable = c.Nullable });
                    }
                    continue;
                }

                if (item.Name == null) continue;                       // unnamed expression: no usable column
                if (!seen.Add(item.Name)) continue;
                var source = item.RefName != null ? Lookup(item.RefQualifier, item.RefName) : null;
                var tok = m.Tokens[item.NameToken];
                output.Columns.Add(new OutputColumn
                {
                    Name = item.Name,
                    Type = source?.Type ?? "",
                    Nullable = source == null || source.Nullable,
                    IsAlias = item.IsAlias,
                    Start = tok.Start,
                    Length = tok.Length
                });
            }
            return output;
        }

        /// <summary>The output of the statement's main SELECT (the first one outside any parentheses, so CTE bodies are skipped), or null.</summary>
        public static SelectOutput ReadTopLevel(SqlModel m, DbSchema schema)
        {
            var toks = m.Tokens;
            int depth = 0;
            for (int i = 0; i < toks.Count; i++)
            {
                var t = toks[i];
                if (t.IsOp(m.Text, '(')) depth++;
                else if (t.IsOp(m.Text, ')')) depth--;
                else if (depth == 0 && t.IsWord(m.Text, "select"))
                {
                    var scope = m.ScopeAt(t.Start);
                    var root = scope;
                    while (root != null && root.Parent != null) root = root.Parent;
                    if (root == null || (root.FirstWord != "select" && root.FirstWord != "with")) return null;
                    return Read(m, i, scope, schema);
                }
            }
            return null;
        }

        /// <summary>Every name a select list gives to a column anywhere in the text (so they are never mistaken for unknown columns).</summary>
        public static HashSet<string> CollectAliases(SqlModel m)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var toks = m.Tokens;
            for (int i = 0; i < toks.Count; i++)
            {
                if (!toks[i].IsWord(m.Text, "select")) continue;
                foreach (var item in ReadItems(m, i))
                    if (item.IsAlias && item.Name != null) names.Add(item.Name);
            }
            return names;
        }
    }
}
