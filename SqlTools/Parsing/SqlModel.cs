using SqlTools.Schema;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlTools.Parsing
{
    internal enum SourceKind { Table, Derived, Function, Unknown, Temp, Creation }

    internal sealed class SqlSource
    {
        public string[] Parts = new string[0];
        public int[] PartStarts = new int[0];
        public int[] PartLengths = new int[0];
        public string Alias;
        public SourceKind Kind = SourceKind.Table;
        public bool IsJoin;
        public bool IsInsertTarget;
        public bool TrailingDot;
        public int KeywordOffset;
        public SqlScope Scope;
        public string Database;            // MyDb in MyDb.dbo.Users (null for the {hole} case)
        public bool DatabaseIsDynamic;     // true when the database part was {Globals.databasename} / {GetDb()}
        public string DatabaseExpression;  // the C# expression of a hole used as database qualifier ("Globals.archiveDb")
        public int InnerOpen = -1;         // Derived: token index of the "(" of "(SELECT ...) alias"
        public int AliasToken = -1;        // token index of the alias, -1 if none

        public string LastPart => Parts.Length == 0 ? null : Parts[Parts.Length - 1];
        /// <summary>What you type in front of a column: the alias if there is one, else the table name.</summary>
        public string Qualifier => Alias ?? LastPart;
        public int NameStart => PartStarts.Length == 0 ? -1 : PartStarts[0];
        public int NameEnd => PartStarts.Length == 0 ? -1 : PartStarts[PartStarts.Length - 1] + PartLengths[PartLengths.Length - 1];
    }

    internal sealed class CteDef
    {
        public string Name;
        public int OpenParen;               // token index of the "(" that starts the body
        public string[] ExplicitColumns;    // WITH c (a, b) AS (...)
    }

    internal sealed class SqlScope
    {
        public SqlScope Parent;
        public bool IsRoot;
        public int StartOffset;
        public int EndOffset = int.MaxValue;
        public string FirstWord = "";
        public readonly List<SqlSource> Sources = new List<SqlSource>();
        public readonly HashSet<string> CteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, CteDef> Ctes = new Dictionary<string, CteDef>(StringComparer.OrdinalIgnoreCase);
        public int InsertListStart = -1;
        public int InsertListEnd = int.MaxValue;
        public SqlSource InsertTarget;
    }

    internal sealed class ColumnRef
    {
        public SqlScope Scope;
        public string[] Qualifier;
        public int QualifierStart;
        public int QualifierEnd;
        public string Column;
        public int ColumnStart;
        public int ColumnLength;
    }

    internal sealed class SqlModel
    {
        public string Text;
        public bool RawQuotes;
        /// <summary>Tokens without comments.</summary>
        public List<SqlToken> Tokens;
        public readonly List<SqlScope> Scopes = new List<SqlScope>();
        public readonly List<SqlSource> Sources = new List<SqlSource>();
        public readonly List<ColumnRef> ColumnRefs = new List<ColumnRef>();
        public readonly List<string> Variables = new List<string>();

        /// <summary>The C# expressions behind the placeholder characters (empty when the text has no holes or they are unknown).</summary>
        public IReadOnlyList<SqlHole> Holes = new SqlHole[0];
        /// <summary>C# expression (normalised, see <see cref="NormalizeExpression"/>) -> database name, e.g. "Globals.archiveDb" -> "Archive".</summary>
        public IReadOnlyDictionary<string, string> DatabaseAliases;

        // ---- derived tables / CTEs: columns come from the query's own select lists ----
        private readonly Dictionary<object, DbTable> _synth = new Dictionary<object, DbTable>();
        private DbSchema _synthSchema;
        internal readonly HashSet<int> Building = new HashSet<int>();
        private HashSet<string> _aliasNames;

        public static string NormalizeExpression(string expression) =>
            string.IsNullOrEmpty(expression) ? "" : new string(expression.Where(ch => !char.IsWhiteSpace(ch)).ToArray());

        public SqlHole HoleAt(int virtualOffset)
        {
            foreach (var h in Holes) if (h.Offset == virtualOffset) return h;
            return null;
        }

        /// <summary>Names the select lists give to their columns anywhere in the text (AS x, "expr x", "x = expr").</summary>
        public HashSet<string> AliasNames => _aliasNames ?? (_aliasNames = SqlSelectList.CollectAliases(this));

        public SqlScope ScopeAt(int offset)
        {
            SqlScope best = null;
            foreach (var s in Scopes)
                if (s.StartOffset <= offset && offset <= s.EndOffset && (best == null || s.StartOffset >= best.StartOffset))
                    best = s;
            return best ?? Scopes.FirstOrDefault();
        }

        /// <summary>Sources visible from a scope, innermost first.</summary>
        public static IEnumerable<SqlSource> VisibleSources(SqlScope scope)
        {
            for (var s = scope; s != null; s = s.Parent)
                foreach (var src in s.Sources) yield return src;
        }

        public static bool IsCte(SqlScope scope, string name)
        {
            for (var s = scope; s != null; s = s.Parent)
                if (s.CteNames.Contains(name)) return true;
            return false;
        }

        public static CteDef FindCte(SqlScope scope, string name)
        {
            for (var s = scope; s != null; s = s.Parent)
                if (s.Ctes.TryGetValue(name, out var def)) return def;
            return null;
        }

        /// <summary>Finds the source an "x." or "schema.table." qualifier refers to.</summary>
        public static SqlSource FindSource(SqlScope scope, string[] qualifier)
        {
            if (qualifier == null || qualifier.Length == 0) return null;
            foreach (var src in VisibleSources(scope).Where(x => !x.TrailingDot))
            {
                if (qualifier.Length == 1)
                {
                    if (Eq(src.Alias, qualifier[0])) return src;
                }
            }
            foreach (var src in VisibleSources(scope).Where(x => !x.TrailingDot))
            {
                if (qualifier.Length == 1 && src.Alias == null && Eq(src.LastPart, qualifier[0])) return src;
                if (qualifier.Length == 1 && Eq(src.LastPart, qualifier[0]) && src.Kind == SourceKind.Table) return src;
                if (qualifier.Length == 2 && src.Parts.Length == 2 && Eq(src.Parts[0], qualifier[0]) && Eq(src.Parts[1], qualifier[1])) return src;
            }
            return null;
        }

        private static bool Eq(string a, string b) => a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The schema a source's table lives in: the main one for plain names and {hole}.dbo.X, the matching entry of
        /// <see cref="DbSchema.Databases"/> for Archive.dbo.X, or null when that database is not known.
        /// </summary>
        public DbSchema SchemaFor(SqlSource src, DbSchema schema)
        {
            if (schema == null || src == null) return null;
            if (src.Database == null || src.DatabaseIsDynamic) return schema;
            var target = schema.ForDatabase(src.Database);
            if (target != null) return target;
            // the main schema's own name is not known (hand-written JSON without "database"): best effort, as before
            return schema.DatabaseKnown || schema.HasOtherDatabases ? null : schema;
        }

        /// <summary>
        /// The table a source stands for: a real table, or for derived tables and CTEs a synthetic one whose columns
        /// come from the select list (check <see cref="DbTable.Partial"/> before trusting a column list to be complete).
        /// </summary>
        public DbTable Resolve(SqlSource src, DbSchema schema)
        {
            if (schema == null || src == null) return null;

            if (!ReferenceEquals(_synthSchema, schema)) { _synth.Clear(); _synthSchema = schema; }

            if (src.Kind == SourceKind.Derived)
                return Synthesize(src, () => SqlSelectList.Build(this, src.Alias ?? "(subquery)", "derived table", src.InnerOpen, null, schema));

            if (src.Kind != SourceKind.Table) return null;

            if (src.Parts.Length == 1)
            {
                var cte = FindCte(src.Scope, src.Parts[0]);
                if (cte != null)
                    return Synthesize(cte, () => SqlSelectList.Build(this, cte.Name, "CTE", cte.OpenParen, cte.ExplicitColumns, schema));
                if (IsCte(src.Scope, src.Parts[0])) return null;
            }

            var target = SchemaFor(src, schema);
            var table = target?.FindTable(src.Parts);
            if (table == null && target != null && ReferenceEquals(target, schema) && (src.Database == null || src.DatabaseIsDynamic))
                table = schema.FindTableInOtherDatabases(src.Parts);
            return table;
        }

        private DbTable Synthesize(object key, Func<DbTable> build)
        {
            if (_synth.TryGetValue(key, out var cached)) return cached;
            var table = build();
            _synth[key] = table;
            return table;
        }

        public static string StripQuotes(string token, bool rawQuotes)
        {
            if (token.Length >= 2 && token[0] == '[' && token[token.Length - 1] == ']')
                return token.Substring(1, token.Length - 2).Replace("]]", "]");
            if (token.Length >= 2 && token[0] == '[') return token.Substring(1);
            if (token.Length >= 2 && token[0] == '`') return token.Trim('`');
            if (token.Length > 0 && token[0] == '"')
            {
                int q = rawQuotes ? 1 : 2;
                if (token.Length >= 2 * q) return token.Substring(q, token.Length - 2 * q);
                return token.Substring(Math.Min(q, token.Length));
            }
            return token;
        }
    }

    internal static class SqlModelBuilder
    {
        private sealed class ParenInfo
        {
            public bool IsSubquery;
            public string Opener;
        }

        // FROM inside these calls is part of their syntax, not a table source: EXTRACT(year FROM d), TRIM(BOTH ' ' FROM x)
        private static readonly HashSet<string> FromInsideFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "extract", "trim", "substring", "overlay", "position"
        };

        private static readonly HashSet<string> UpdateNotASource = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "on", "for", "after", "instead", "of", "before", "do", "no", "when", "or", "and", "not"
        };

        public static SqlModel Build(string text, List<SqlToken> allTokens, bool rawQuotes,
                                     IReadOnlyList<SqlHole> holeInfo = null, IReadOnlyDictionary<string, string> databaseAliases = null)
        {
            var model = new SqlModel { Text = text, RawQuotes = rawQuotes };
            if (holeInfo != null) model.Holes = holeInfo;
            model.DatabaseAliases = databaseAliases;
            var sig = allTokens.Where(t => t.Kind != TokenKind.Comment).ToList();
            model.Tokens = sig;
            int n = sig.Count;

            var parens = new Stack<ParenInfo>();
            var scopes = new Stack<SqlScope>();
            var seenVariables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            SqlScope NewRoot(int start)
            {
                var r = new SqlScope { IsRoot = true, StartOffset = start };
                model.Scopes.Add(r);
                return r;
            }

            scopes.Push(NewRoot(0));
            int stmtStart = 0;

            string W(int idx) => sig[idx].Text(text);
            bool IsOp(int idx, char c) => idx >= 0 && idx < n && sig[idx].IsOp(text, c);
            bool IsWordTok(int idx, string w) => idx >= 0 && idx < n && sig[idx].IsWord(text, w);
            bool IsNameTok(int idx) => idx >= 0 && idx < n &&
                (sig[idx].Kind == TokenKind.Word || sig[idx].Kind == TokenKind.QuotedIdentifier || sig[idx].Kind == TokenKind.Placeholder);

            int MatchParen(int open)
            {
                int depth = 0;
                for (int k = open; k < n; k++)
                {
                    if (IsOp(k, '(')) depth++;
                    else if (IsOp(k, ')') && --depth == 0) return k;
                }
                return -1;
            }

            bool AdjacentToPlaceholder(int idx)
            {
                if (idx > 0 && sig[idx - 1].Kind == TokenKind.Placeholder && sig[idx - 1].End == sig[idx].Start) return true;
                if (idx + 1 < n && sig[idx + 1].Kind == TokenKind.Placeholder && sig[idx + 1].Start == sig[idx].End) return true;
                return false;
            }

            string NameOf(int idx) => SqlModel.StripQuotes(W(idx), rawQuotes);

            for (int i = 0; i < n; i++)
            {
                var t = sig[i];
                var current = scopes.Peek();

                if (current.IsRoot && i == stmtStart)
                    current.FirstWord = t.Kind == TokenKind.Word ? W(i).ToLowerInvariant() : "";

                if (t.Kind == TokenKind.Variable)
                {
                    string v = W(i);
                    if (!v.StartsWith("@@") && seenVariables.Add(v)) model.Variables.Add(v);
                    continue;
                }

                if (t.Kind == TokenKind.Operator)
                {
                    char c = text[t.Start];
                    if (c == ';')
                    {
                        // end of statement: close everything that was left open
                        while (scopes.Count > 1) scopes.Pop();
                        var root = scopes.Peek();
                        root.EndOffset = t.Start;
                        parens.Clear();
                        scopes.Clear();
                        scopes.Push(NewRoot(t.End));
                        stmtStart = i + 1;
                    }
                    else if (c == '(')
                    {
                        bool sub = IsWordTok(i + 1, "select");
                        parens.Push(new ParenInfo { IsSubquery = sub, Opener = i > 0 && sig[i - 1].Kind == TokenKind.Word ? W(i - 1).ToLowerInvariant() : null });
                        if (sub)
                        {
                            var sc = new SqlScope { Parent = current, StartOffset = t.Start };
                            model.Scopes.Add(sc);
                            scopes.Push(sc);
                        }
                    }
                    else if (c == ')')
                    {
                        if (parens.Count > 0)
                        {
                            var p = parens.Pop();
                            if (p.IsSubquery && scopes.Count > 1)
                            {
                                var sc = scopes.Pop();
                                sc.EndOffset = t.Start;
                            }
                        }
                    }
                    continue;
                }

                if (t.Kind == TokenKind.Word)
                {
                    string lower = W(i).ToLowerInvariant();
                    bool handled = true;
                    switch (lower)
                    {
                        case "from":
                        case "join":
                        case "update":
                        case "into":
                        case "using":
                            ParseSources(i, lower, current);
                            break;
                        case "with":
                            if (current.IsRoot && i == stmtStart) ParseCtes(i, current);
                            break;
                        default:
                            handled = false;
                            break;
                    }
                    if (handled && lower != "with") { /* the keyword itself can't start a column ref */ continue; }
                }

                if ((t.Kind == TokenKind.Word || t.Kind == TokenKind.QuotedIdentifier) && !(i > 0 && IsOp(i - 1, '.')))
                    TryColumnRef(i, current);
            }

            // Unterminated trailing statement keeps EndOffset = int.MaxValue, which is what we want while typing.
            return model;

            // ---------------- local functions ----------------

            void TryColumnRef(int i, SqlScope scope)
            {
                if (!IsOp(i + 1, '.')) return;
                var partIdx = new List<int> { i };
                int p = i + 1;
                while (IsOp(p, '.') && p + 1 < n && (IsNameTok(p + 1) || sig[p + 1].IsOp(text, '*')))
                {
                    partIdx.Add(p + 1);
                    p += 2;
                    if (sig[partIdx[partIdx.Count - 1]].Kind == TokenKind.Operator) break; // '*' ends the chain
                }
                if (partIdx.Count is < 2 or > 3) return;
                if (IsOp(p, '(')) return;                       // dbo.fn(...)
                if (partIdx.Any(k => sig[k].Kind == TokenKind.Placeholder || AdjacentToPlaceholder(k))) return;

                int last = partIdx[partIdx.Count - 1];
                var qual = partIdx.Take(partIdx.Count - 1).Select(NameOf).ToArray();
                model.ColumnRefs.Add(new ColumnRef
                {
                    Scope = scope,
                    Qualifier = qual,
                    QualifierStart = sig[partIdx[0]].Start,
                    QualifierEnd = sig[partIdx[partIdx.Count - 2]].End,
                    Column = sig[last].Kind == TokenKind.Operator ? "*" : NameOf(last),
                    ColumnStart = sig[last].Start,
                    ColumnLength = sig[last].Length
                });
            }

            void ParseCtes(int i, SqlScope root)
            {
                int j = i + 1;
                if (IsWordTok(j, "recursive")) j++;
                while (j < n && (sig[j].Kind == TokenKind.Word || sig[j].Kind == TokenKind.QuotedIdentifier))
                {
                    string name = NameOf(j);
                    string[] explicitCols = null;
                    j++;
                    if (IsOp(j, '('))
                    {
                        int k = MatchParen(j);
                        if (k < 0) return;
                        var cols = new List<string>();
                        for (int c = j + 1; c < k; c++)
                            if (sig[c].Kind is TokenKind.Word or TokenKind.QuotedIdentifier) cols.Add(NameOf(c));
                        explicitCols = cols.ToArray();
                        j = k + 1;
                    }
                    if (!IsWordTok(j, "as")) return;
                    j++;
                    while (IsWordTok(j, "not") || IsWordTok(j, "materialized")) j++;
                    if (!IsOp(j, '(')) return;
                    root.CteNames.Add(name);
                    root.Ctes[name] = new CteDef { Name = name, OpenParen = j, ExplicitColumns = explicitCols };
                    int close = MatchParen(j);
                    if (close < 0) return;
                    j = close + 1;
                    if (IsOp(j, ',')) { j++; continue; }
                    return;
                }
            }

            void ParseSources(int i, string kw, SqlScope scope)
            {
                int prevIdx = i - 1;
                if (kw == "from")
                {
                    if (IsWordTok(prevIdx, "distinct")) return;                                   // IS DISTINCT FROM
                    if (parens.Count > 0 && !parens.Peek().IsSubquery && parens.Peek().Opener != null && FromInsideFunctions.Contains(parens.Peek().Opener)) return;
                    if (scope.IsRoot && scope.FirstWord == "fetch") return;                       // FETCH NEXT FROM cursor
                }
                else if (kw == "update")
                {
                    if (prevIdx >= 0 && sig[prevIdx].Kind == TokenKind.Word && UpdateNotASource.Contains(W(prevIdx))) return;
                    if (IsOp(i + 1, '(')) return;                                                 // IF UPDATE(col)
                }
                else if (kw == "using")
                {
                    if (!(scope.IsRoot && (scope.FirstWord == "merge" || scope.FirstWord == "delete"))) return;
                    if (IsOp(i + 1, '(')) return;
                }

                bool isInsertInto = false;
                if (kw == "into")
                {
                    for (int k = i - 1; k >= Math.Max(stmtStart, i - 4); k--)
                        if (sig[k].Kind == TokenKind.Word)
                        {
                            string w = W(k).ToLowerInvariant();
                            if (w is "insert" or "merge" or "replace") { isInsertInto = true; break; }
                        }
                }

                int j = i + 1;
                while (true)
                {
                    var src = ParseOne(ref j, i, kw, isInsertInto, scope);
                    if (src == null) break;
                    src.Scope = scope;
                    scope.Sources.Add(src);
                    model.Sources.Add(src);
                    if (kw == "from" && IsOp(j, ',')) { j++; continue; }
                    break;
                }
            }

            SqlSource ParseOne(ref int j, int kwIdx, string kw, bool isInsertInto, SqlScope scope)
            {
                if (j >= n) return null;
                var first = sig[j];
                var src = new SqlSource { IsJoin = kw == "join", KeywordOffset = sig[kwIdx].Start, IsInsertTarget = isInsertInto };

                if (first.IsOp(text, '('))
                {
                    int close = MatchParen(j);
                    if (close < 0) return null;
                    src.InnerOpen = j;
                    j = close + 1;
                    src.Kind = SourceKind.Derived;
                    ParseAlias(ref j, src);
                    if (IsOp(j, '(')) { int k = MatchParen(j); if (k > 0) j = k + 1; }
                    return src;
                }

                if (!IsNameTok(j)) return null;
                if (first.Kind == TokenKind.Word && SqlVocabulary.ClauseWords.Contains(W(j))) return null;

                var parts = new List<string>();
                var starts = new List<int>();
                var lengths = new List<int>();
                var holes = new List<bool>();
                bool hasPlaceholder = false;
                bool doubleDot = false;
                int p = j;
                while (true)
                {
                    var tk = sig[p];
                    bool isHole = tk.Kind == TokenKind.Placeholder;
                    if (!isHole && AdjacentToPlaceholder(p)) hasPlaceholder = true;      // Users_{suffix}
                    holes.Add(isHole);
                    parts.Add(NameOf(p));
                    starts.Add(tk.Start);
                    lengths.Add(tk.Length);
                    p++;
                    if (IsOp(p, '.'))
                    {
                        p++;
                        if (IsOp(p, '.')) doubleDot = true;
                        while (IsOp(p, '.')) p++;                // db..table
                        if (IsNameTok(p)) continue;
                        src.TrailingDot = true;
                    }
                    break;
                }
                j = p;

                // Database qualifier: {db}.dbo.Table, {db}..Table, {x}.Table, MyDb.dbo.Table.
                // It is removed from the parts so everything downstream sees schema.table / table.
                int dbCount = 0;
                if (parts.Count >= 3) dbCount = parts.Count - 2;
                else if (parts.Count == 2 && (doubleDot || holes[0])) dbCount = 1;

                if (dbCount > 1) hasPlaceholder = true;                  // server.db.schema.table: don't guess
                else if (dbCount == 1)
                {
                    src.Database = holes[0] ? null : parts[0];
                    src.DatabaseIsDynamic = holes[0];
                    if (holes[0])
                    {
                        // {Globals.archiveDb}.dbo.Orders: a configured constant names a specific database
                        var hole = model.HoleAt(starts[0]);
                        if (hole != null)
                        {
                            src.DatabaseExpression = hole.Expression;
                            if (model.DatabaseAliases != null &&
                                model.DatabaseAliases.TryGetValue(SqlModel.NormalizeExpression(hole.Expression), out var aliased) &&
                                !string.IsNullOrEmpty(aliased))
                            {
                                src.Database = aliased;
                                src.DatabaseIsDynamic = false;
                            }
                        }
                    }
                    parts.RemoveAt(0); starts.RemoveAt(0); lengths.RemoveAt(0); holes.RemoveAt(0);
                }
                if (holes.Any(h => h)) hasPlaceholder = true;            // a hole anywhere else (dbo.{table}) = unknown

                src.Parts = parts.ToArray();
                src.PartStarts = starts.ToArray();
                src.PartLengths = lengths.ToArray();

                if (IsOp(j, '(') && !isInsertInto && !src.TrailingDot)
                {
                    src.Kind = SourceKind.Function;           // dbo.fn_Something(...), OPENJSON(...), STRING_SPLIT(...)
                    int close = MatchParen(j);
                    j = close < 0 ? n : close + 1;
                }
                else if (isInsertInto && IsOp(j, '('))
                {
                    scope.InsertTarget = src;
                    scope.InsertListStart = sig[j].Start;
                    int close = MatchParen(j);
                    scope.InsertListEnd = close < 0 ? int.MaxValue : sig[close].Start;
                }

                if (src.Kind == SourceKind.Table)
                {
                    if (hasPlaceholder) src.Kind = SourceKind.Unknown;
                    else if (parts[0].StartsWith("#")) src.Kind = SourceKind.Temp;
                    else if (kw == "into" && !isInsertInto) src.Kind = SourceKind.Creation;
                }

                if (!src.TrailingDot && !isInsertInto && kw != "into")
                {
                    ParseAlias(ref j, src);
                    if (IsWordTok(j, "with") && IsOp(j + 1, '(')) { int k = MatchParen(j + 1); if (k > 0) j = k + 1; }   // WITH (NOLOCK)
                }
                return src;
            }

            void ParseAlias(ref int j, SqlSource src)
            {
                bool hadAs = false;
                if (IsWordTok(j, "as")) { hadAs = true; j++; }
                if (j < n && (sig[j].Kind == TokenKind.QuotedIdentifier ||
                              sig[j].Kind == TokenKind.Word && (hadAs || !SqlVocabulary.ClauseWords.Contains(W(j)))))
                {
                    src.Alias = NameOf(j);
                    src.AliasToken = j;
                    j++;
                }
            }
        }
    }
}
