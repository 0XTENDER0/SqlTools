using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SqlTools.Schema;

namespace SqlTools.Parsing
{
    internal enum SuggestionKind { Keyword, Function, Operator, DataType, Variable, Table, View, Column, Alias, Schema, Procedure, Snippet, Join }
    internal enum KeywordCase { Upper, Lower, MatchTyped }
    internal enum ColumnQualification { Never, WhenAmbiguous, WhenMultipleSources }

    internal sealed class Suggestion
    {
        public string Display;
        public string Insert;
        public string Filter;
        public string Detail;
        /// <summary>Grey text shown after the item (a column's type, "table", "keyword"...).</summary>
        public string Suffix;
        public SuggestionKind Kind;
        public int Rank;
    }

    internal sealed class SqlCompletionSettings
    {
        public KeywordCase KeywordCase = KeywordCase.Upper;
        public ColumnQualification Qualify = ColumnQualification.WhenAmbiguous;
        public bool IncludeDefaultSchema;
        /// <summary>Offer statement starters (SELECT, INSERT...) at the start of an empty/new statement.</summary>
        public bool AllowStatementStart = true;
        /// <summary>After FROM / JOIN also offer "Table t" (a unique alias built from the table name's initials).</summary>
        public bool SuggestTableAliases = true;
    }

    internal enum ContextKind { StatementStart, Table, Expression, AfterSource, Qualified, InsertColumns, DataType, Variable, Procedure, DatabaseQualified }

    internal sealed class SqlCompletionContext
    {
        public ContextKind Kind;
        public int ReplaceStart;          // virtual offsets
        public int ReplaceLength;
        public string Prefix = "";
        public bool InBracket;
        public bool BracketTerminated;
        public string[] Qualifier;
        public SqlModel Model;
        public SqlScope Scope;
        public string NearestClause;
        public int NearestClauseOffset = -1;
        public bool PrevIsClauseKeyword;
        /// <summary>Name of the database a {constant}. qualifier stands for (see SqlModel.DatabaseAliases), or null for the main one.</summary>
        public string Database;
        /// <summary>The caret is where a table goes after FROM / JOIN (so "Table alias" suggestions make sense).</summary>
        public bool OfferAliases;
        public int CaretToken = -1;       // index into the full (comment-including) token list, -1 if none
    }

    internal sealed class SqlCompletionResult
    {
        public int ReplaceStart;
        public int ReplaceLength;
        public List<Suggestion> Items = new List<Suggestion>();
    }

    internal static class SqlCompletionEngine
    {
        private static readonly HashSet<string> ClauseKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "select", "from", "join", "where", "on", "group", "order", "having", "set", "values", "into", "update", "insert",
            "delete", "union", "exec", "execute", "declare", "table", "using", "merge"
        };

        private static readonly HashSet<string> SourceClauses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "from", "join", "update", "into", "table", "using"
        };

        private static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "add", "all", "alter", "and", "any", "as", "asc", "authorization", "backup", "begin", "between", "break", "by", "cascade",
            "case", "check", "close", "clustered", "column", "commit", "constraint", "create", "cross", "current", "cursor", "database",
            "declare", "default", "delete", "deny", "desc", "distinct", "drop", "else", "end", "exec", "execute", "exists", "external",
            "fetch", "file", "for", "foreign", "from", "full", "function", "grant", "group", "having", "identity", "if", "in", "index",
            "inner", "insert", "into", "is", "join", "key", "left", "like", "load", "merge", "national", "not", "null", "of", "off", "on",
            "open", "option", "or", "order", "outer", "over", "percent", "plan", "primary", "print", "proc", "procedure", "public", "read",
            "references", "restore", "return", "revoke", "right", "rollback", "rule", "schema", "select", "set", "some", "statistics",
            "table", "then", "to", "top", "tran", "transaction", "trigger", "truncate", "union", "unique", "update", "use", "user", "values",
            "view", "when", "where", "while", "with"
        };

        private static readonly Regex PlainIdentifier = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

        // ------------------------------------------------------------------------------------------------
        // Step 1: where is the caret and what does the user want there?
        // ------------------------------------------------------------------------------------------------

        public static SqlCompletionContext Analyze(string text, bool rawQuotes, List<SqlToken> all, int caret, DbSchema schema, SqlCompletionSettings settings,
                                                   IReadOnlyList<SqlHole> holes = null, IReadOnlyDictionary<string, string> databaseAliases = null)
        {
            var ctx = new SqlCompletionContext { ReplaceStart = caret, ReplaceLength = 0 };
            int anchor = caret;       // everything before this offset is "what came before the word being typed"
            bool variableCtx = false;

            for (int i = 0; i < all.Count; i++)
            {
                var t = all[i];
                if (!(t.Start < caret && caret <= t.End)) continue;
                ctx.CaretToken = i;

                switch (t.Kind)
                {
                    case TokenKind.Comment:
                    {
                        bool block = text[t.Start] == '/';
                        bool closed = block && t.Length >= 4 && text[t.End - 2] == '*' && text[t.End - 1] == '/';
                        if (!closed || caret < t.End) return null;
                        break;
                    }
                    case TokenKind.String:
                    {
                        bool terminated = t.Length >= 2 && text[t.End - 1] == '\'';
                        if (!terminated || caret < t.End) return null;
                        break;
                    }
                    case TokenKind.Number:
                    case TokenKind.Placeholder:
                        return null;
                    case TokenKind.Variable:
                        variableCtx = true;
                        anchor = t.Start;
                        ctx.ReplaceStart = t.Start;
                        ctx.ReplaceLength = t.Length;
                        ctx.Prefix = text.Substring(t.Start, caret - t.Start);
                        break;
                    case TokenKind.Word:
                        anchor = t.Start;
                        ctx.ReplaceStart = t.Start;
                        ctx.ReplaceLength = t.Length;
                        ctx.Prefix = text.Substring(t.Start, caret - t.Start);
                        break;
                    case TokenKind.QuotedIdentifier:
                    {
                        if (text[t.Start] != '[') return null;
                        bool terminated = t.Length >= 2 && text[t.End - 1] == ']';
                        if (terminated && caret == t.End) break;       // "[abc]|" counts as after the identifier
                        ctx.InBracket = true;
                        ctx.BracketTerminated = terminated;
                        anchor = t.Start;
                        ctx.ReplaceStart = t.Start + 1;
                        ctx.ReplaceLength = (terminated ? t.End - 1 : t.End) - ctx.ReplaceStart;
                        ctx.Prefix = text.Substring(ctx.ReplaceStart, Math.Max(0, caret - ctx.ReplaceStart));
                        break;
                    }
                    case TokenKind.Operator:
                        if (text[t.Start] == '@')
                        {
                            // a lone "@@" lexes as two operators; treat it as one prefix
                            int from = t.Start > 0 && text[t.Start - 1] == '@' ? t.Start - 1 : t.Start;
                            variableCtx = true;
                            anchor = from;
                            ctx.ReplaceStart = from;
                            ctx.ReplaceLength = t.End - from;
                            ctx.Prefix = text.Substring(from, t.End - from);
                        }
                        break;
                }
                break;
            }

            var model = SqlModelBuilder.Build(text, all, rawQuotes, holes, databaseAliases);
            ctx.Model = model;
            ctx.Scope = model.ScopeAt(caret);
            var tokens = model.Tokens;

            int prev = -1;
            for (int k = tokens.Count - 1; k >= 0; k--)
                if (tokens[k].End <= anchor) { prev = k; break; }

            if (variableCtx || ctx.Prefix.StartsWith("@"))
            {
                ctx.Kind = ContextKind.Variable;
                return ctx;
            }

            // --- alias.|  /  schema.|  /  schema.table.| ---
            if (prev >= 0 && tokens[prev].IsOp(text, '.'))
            {
                var parts = new List<string>();
                int j = prev - 1;
                while (j >= 0 && (tokens[j].Kind == TokenKind.Word || tokens[j].Kind == TokenKind.QuotedIdentifier) && parts.Count < 3)
                {
                    parts.Insert(0, SqlModel.StripQuotes(tokens[j].Text(text), rawQuotes));
                    if (j - 1 >= 0 && tokens[j - 1].IsOp(text, '.')) j -= 2; else break;
                }
                if (parts.Count == 0)
                {
                    // FROM {Globals.databasename}.|  -> the hole is a database name: offer the schemas
                    bool afterHole = prev - 1 >= 0 && tokens[prev - 1].Kind == TokenKind.Placeholder;
                    bool inSourcePosition = prev - 2 >= 0 && tokens[prev - 2].Kind == TokenKind.Word && SourceClauses.Contains(tokens[prev - 2].Text(text));
                    if (!afterHole || !inSourcePosition) return null;
                    ctx.Kind = ContextKind.DatabaseQualified;
                    ctx.Qualifier = new string[0];
                    ctx.Database = AliasedDatabase(model, tokens[prev - 1]);
                    return ctx;
                }
                ctx.Kind = ContextKind.Qualified;
                ctx.Qualifier = parts.ToArray();
                // {Globals.archiveDb}.dbo.|  -> a hole in front of the qualifier may name another database
                if (j >= 0 && tokens[j].Kind == TokenKind.Placeholder) ctx.Database = AliasedDatabase(model, tokens[j]);
                ctx.OfferAliases = IsSourcePosition(tokens, text, j);
                return ctx;
            }

            // --- statement start ---
            if (prev < 0 || tokens[prev].IsOp(text, ';'))
            {
                if (!settings.AllowStatementStart) return null;
                ctx.Kind = ContextKind.StatementStart;
                return ctx;
            }

            // --- INSERT INTO t (| ---
            var scope = ctx.Scope;
            if (scope != null && scope.InsertTarget != null && scope.InsertListStart >= 0 &&
                caret > scope.InsertListStart && caret <= scope.InsertListEnd)
            {
                ctx.Kind = ContextKind.InsertColumns;
                return ctx;
            }

            // --- scan backwards for the governing clause keyword and the innermost open paren ---
            int bal = 0;
            string opener = null;
            bool inParen = false;
            string nearest = null;
            int nearestIdx = -1;
            for (int k = prev; k >= 0; k--)
            {
                var tk = tokens[k];
                if (scope != null && !scope.IsRoot && tk.Start <= scope.StartOffset) break;
                if (scope != null && scope.IsRoot && tk.Start < scope.StartOffset) break;

                if (tk.IsOp(text, ')')) bal++;
                else if (tk.IsOp(text, '('))
                {
                    if (bal > 0) bal--;
                    else if (!inParen)
                    {
                        inParen = true;
                        opener = k > 0 && tokens[k - 1].Kind == TokenKind.Word ? tokens[k - 1].Text(text).ToLowerInvariant() : null;
                    }
                }
                else if (bal == 0 && tk.Kind == TokenKind.Word)
                {
                    string w = tk.Text(text);
                    if (ClauseKeywords.Contains(w)) { nearest = w.ToLowerInvariant(); nearestIdx = k; break; }
                }
            }
            ctx.NearestClause = nearest;
            ctx.NearestClauseOffset = nearestIdx >= 0 ? tokens[nearestIdx].Start : -1;
            ctx.PrevIsClauseKeyword = nearestIdx >= 0 && nearestIdx == prev;

            var prevTok = tokens[prev];
            string prevWord = prevTok.Kind == TokenKind.Word ? prevTok.Text(text).ToLowerInvariant() : null;

            // CAST(x AS |)   CONVERT(|   DECLARE @x |
            if (prevWord == "as" && (opener == "cast" || opener == "try_cast")) { ctx.Kind = ContextKind.DataType; return ctx; }
            if (prevTok.IsOp(text, '(') && (opener == "convert" || opener == "try_convert")) { ctx.Kind = ContextKind.DataType; return ctx; }
            if (nearest == "declare" && (prevTok.Kind == TokenKind.Variable || prevWord == "as")) { ctx.Kind = ContextKind.DataType; return ctx; }

            if (nearest == "exec" || nearest == "execute")
            {
                if (ctx.PrevIsClauseKeyword) { ctx.Kind = ContextKind.Procedure; return ctx; }
            }

            if (nearest != null && SourceClauses.Contains(nearest) && !inParen)
            {
                if (ctx.PrevIsClauseKeyword || (nearest == "from" && prevTok.IsOp(text, ',')))
                {
                    ctx.Kind = ContextKind.Table;
                    ctx.OfferAliases = nearest == "from" || nearest == "join";
                    return ctx;
                }
                bool prevIsIdentifier = prevTok.Kind == TokenKind.QuotedIdentifier || prevTok.IsOp(text, ')') ||
                    (prevWord != null && !SqlVocabulary.Keywords.Contains(prevWord) && !SqlVocabulary.Operators.Contains(prevWord) && !SqlVocabulary.ClauseWords.Contains(prevWord));
                if (prevIsIdentifier && (nearest == "from" || nearest == "join" || nearest == "update" || nearest == "into"))
                {
                    ctx.Kind = ContextKind.AfterSource;
                    return ctx;
                }
            }

            ctx.Kind = ContextKind.Expression;
            return ctx;
        }

        private static string AliasedDatabase(SqlModel model, SqlToken hole)
        {
            var info = model.HoleAt(hole.Start);
            if (info == null || model.DatabaseAliases == null) return null;
            return model.DatabaseAliases.TryGetValue(SqlModel.NormalizeExpression(info.Expression), out var db) && !string.IsNullOrEmpty(db) ? db : null;
        }

        /// <summary>
        /// Is the qualifier that starts at token <paramref name="first"/> sitting where a table goes (right after FROM / JOIN,
        /// or after a comma in a FROM list)?
        /// </summary>
        private static bool IsSourcePosition(List<SqlToken> tokens, string text, int first)
        {
            int k = first - 1;
            if (first < 0 || k < 0) return false;
            if (tokens[k].Kind == TokenKind.Word) return tokens[k].IsWord(text, "from") || tokens[k].IsWord(text, "join");
            if (!tokens[k].IsOp(text, ',')) return false;
            for (k--; k >= 0; k--)
            {
                var t = tokens[k];
                if (t.IsOp(text, '(') || t.IsOp(text, ')') || t.IsOp(text, ';')) return false;
                if (t.Kind != TokenKind.Word) continue;
                if (t.IsWord(text, "from") || t.IsWord(text, "join")) return true;
                if (ClauseKeywords.Contains(t.Text(text))) return false;
            }
            return false;
        }

        // ------------------------------------------------------------------------------------------------
        // Step 2: build the suggestion list for that context
        // ------------------------------------------------------------------------------------------------

        public static SqlCompletionResult BuildItems(SqlCompletionContext ctx, DbSchema schema, SqlCompletionSettings s)
        {
            var items = new List<Suggestion>();
            var model = ctx.Model;
            var scope = ctx.Scope;

            switch (ctx.Kind)
            {
                case ContextKind.StatementStart:
                    foreach (var e in SqlVocabulary.StatementStartKeywords) AddKeyword(items, e, ctx, s, SuggestionKind.Keyword, 1);
                    foreach (var snip in SqlVocabulary.StatementSnippets)
                        items.Add(new Suggestion { Display = snip.Key, Insert = snip.Value, Filter = snip.Key, Kind = SuggestionKind.Snippet, Rank = 0, Detail = "snippet", Suffix = "snippet" });
                    break;

                case ContextKind.Table:
                    AddTables(items, schema, scope, ctx, s, null);
                    break;

                case ContextKind.Procedure:
                    if (schema != null)
                        foreach (var p in schema.Procedures)
                            items.Add(new Suggestion
                            {
                                Display = p.Name, Insert = Fit(ctx, schema.IsDefaultSchema(p.Schema) && !s.IncludeDefaultSchema ? Quote(p.Name) : Quote(p.Schema) + "." + Quote(p.Name)),
                                Filter = p.Name + " " + p.FullName, Detail = "stored procedure " + p.FullName, Suffix = "procedure", Kind = SuggestionKind.Procedure, Rank = 1
                            });
                    break;

                case ContextKind.DataType:
                    foreach (var e in SqlVocabulary.CompletionDataTypes) AddKeyword(items, e, ctx, s, SuggestionKind.DataType, 1);
                    break;

                case ContextKind.Variable:
                    AddVariables(items, ctx);
                    break;

                case ContextKind.AfterSource:
                    foreach (var e in AfterSourceList(ctx)) AddKeyword(items, e, ctx, s, SuggestionKind.Keyword, 1);
                    break;

                case ContextKind.InsertColumns:
                {
                    var table = model.Resolve(scope.InsertTarget, schema);
                    if (table != null)
                        foreach (var c in table.Columns) items.Add(ColumnItem(table, c, null, ctx));
                    break;
                }

                case ContextKind.Qualified:
                    AddQualified(items, ctx, schema, s);
                    break;

                case ContextKind.DatabaseQualified:
                    if (schema != null)
                    {
                        var db = ctx.Database != null ? schema.ForDatabase(ctx.Database) : schema;
                        if (db != null) AddSchemaNames(items, db, ctx);
                    }
                    break;

                case ContextKind.Expression:
                    AddExpression(items, ctx, schema, s);
                    break;
            }

            if (items.Count == 0) return null;
            return new SqlCompletionResult { ReplaceStart = ctx.ReplaceStart, ReplaceLength = ctx.ReplaceLength, Items = items };
        }

        // ---- individual item builders ----

        private static IEnumerable<SqlVocabulary.Entry> AfterSourceList(SqlCompletionContext ctx)
        {
            switch (ctx.NearestClause)
            {
                case "update": return new[] { new SqlVocabulary.Entry("set", WordCategory.Keyword), new SqlVocabulary.Entry("as", WordCategory.Keyword) };
                case "into": return new[] { new SqlVocabulary.Entry("values", WordCategory.Keyword), new SqlVocabulary.Entry("select", WordCategory.Keyword), new SqlVocabulary.Entry("default values", WordCategory.Keyword) };
                default: return SqlVocabulary.AfterSourceKeywords;
            }
        }

        private static void AddTables(List<Suggestion> items, DbSchema schema, SqlScope scope, SqlCompletionContext ctx, SqlCompletionSettings s, string onlySchema)
        {
            if (onlySchema == null)
                for (var sc = scope; sc != null; sc = sc.Parent)
                    foreach (var cte in sc.CteNames)
                        items.Add(new Suggestion { Display = cte, Insert = Fit(ctx, Quote(cte)), Filter = cte, Detail = "CTE", Suffix = "CTE", Kind = SuggestionKind.Table, Rank = 0 });

            if (schema == null) return;

            bool aliases = s.SuggestTableAliases && ctx.OfferAliases && !ctx.InBracket;
            HashSet<string> taken = null;
            if (aliases)
            {
                taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var src in SqlModel.VisibleSources(scope)) if (src.Qualifier != null) taken.Add(src.Qualifier);
                for (var sc = scope; sc != null; sc = sc.Parent) foreach (var cte in sc.CteNames) taken.Add(cte);
            }

            IEnumerable<DbTable> tables = onlySchema == null ? schema.Tables : schema.TablesInSchema(onlySchema);
            foreach (var t in tables)
            {
                bool qualify = onlySchema == null && (s.IncludeDefaultSchema || !schema.IsDefaultSchema(t.Schema)) && !string.IsNullOrEmpty(t.Schema);
                string insert = qualify ? Quote(t.Schema) + "." + Quote(t.Name) : Quote(t.Name);
                string display = qualify ? t.FullName : t.Name;
                string detail = (t.IsView ? "view " : "table ") + t.FullName + " (" + t.Columns.Count + " columns)";
                var kind = t.IsView ? SuggestionKind.View : SuggestionKind.Table;
                items.Add(new Suggestion
                {
                    Display = display,
                    Insert = Fit(ctx, insert),
                    Filter = t.Name + " " + t.FullName,
                    Detail = detail,
                    Suffix = t.IsView ? "view" : "table",
                    Kind = kind,
                    Rank = 1
                });

                if (aliases)
                {
                    string alias = SuggestAlias(t.Name, taken);
                    items.Add(new Suggestion
                    {
                        Display = display + " " + alias,
                        Insert = insert + " " + alias,
                        Filter = t.Name + " " + t.FullName,
                        Detail = detail + " with alias " + alias,
                        Suffix = "+ alias",
                        Kind = kind,
                        Rank = 2
                    });
                }
            }
        }

        private static readonly Regex NameWords = new Regex(@"[A-Z]?[a-z0-9]+|[A-Z]+(?![a-z])|[0-9]+", RegexOptions.Compiled);

        /// <summary>
        /// A short alias from the initials of the table name's words (angebot_verpackung_sprache -> avs, OrderItems -> oi),
        /// made unique among <paramref name="taken"/> and never a SQL keyword.
        /// </summary>
        internal static string SuggestAlias(string tableName, ISet<string> taken)
        {
            var words = NameWords.Matches(tableName ?? "").Cast<Match>().Select(m => m.Value).Where(w => w.Length > 0 && char.IsLetter(w[0])).ToList();
            string initials = string.Concat(words.Select(w => char.ToLowerInvariant(w[0])));
            if (initials.Length == 0) initials = "t";
            if (initials.Length > 4) initials = initials.Substring(0, 4);

            string candidate = initials;
            int n = 2;
            while ((taken != null && taken.Contains(candidate)) || Reserved.Contains(candidate) || SqlVocabulary.Keywords.Contains(candidate) ||
                   SqlVocabulary.Operators.Contains(candidate) || SqlVocabulary.ClauseWords.Contains(candidate) || SqlVocabulary.Functions.Contains(candidate))
                candidate = initials + n++;
            taken?.Add(candidate);
            return candidate;
        }

        private static void AddVariables(List<Suggestion> items, SqlCompletionContext ctx)
        {
            string typed = ctx.Prefix;
            foreach (var v in ctx.Model.Variables)
            {
                if (string.Equals(v, typed, StringComparison.OrdinalIgnoreCase) && ctx.Model.Variables.Count(x => x.Equals(v, StringComparison.OrdinalIgnoreCase)) == 1)
                    continue;
                items.Add(new Suggestion { Display = v, Insert = v, Filter = v, Detail = "variable / parameter used in this query", Suffix = "variable", Kind = SuggestionKind.Variable, Rank = 0 });
            }
            if (typed.StartsWith("@@"))
                foreach (var sv in SqlVocabulary.SystemVariables)
                    items.Add(new Suggestion { Display = sv.ToUpperInvariant(), Insert = sv.ToUpperInvariant(), Filter = sv, Detail = "system function", Suffix = "system", Kind = SuggestionKind.Function, Rank = 2 });
        }

        private static void AddSchemaNames(List<Suggestion> items, DbSchema schema, SqlCompletionContext ctx)
        {
            foreach (var name in schema.SchemaNames)
                items.Add(new Suggestion { Display = name, Insert = Fit(ctx, Quote(name)), Filter = name, Detail = "schema", Suffix = "schema", Kind = SuggestionKind.Schema, Rank = 1 });
        }

        private static void AddQualified(List<Suggestion> items, SqlCompletionContext ctx, DbSchema schema, SqlCompletionSettings s)
        {
            var scope = ctx.Scope;
            var q = ctx.Qualifier;
            var src = SqlModel.FindSource(scope, q);
            DbTable table = null;
            if (src != null)
            {
                table = ctx.Model.Resolve(src, schema);
                if (table == null) return;               // temp table / function / unknown source: columns unknown
            }
            else if (schema != null)
            {
                var db = schema;
                if (ctx.Database != null)
                {
                    // {Globals.archiveDb}.dbo.|  : the constant is configured to be another database
                    db = schema.ForDatabase(ctx.Database);
                    if (db == null) return;
                }
                else
                {
                    // MyDb.| / MyDb.dbo.| / MyDb.dbo.Users.|  where MyDb is the main database or one of the other known ones
                    var named = q.Length >= 1 ? schema.ForDatabase(q[0]) : null;
                    if (named != null && !schema.IsSchemaName(q[0]))
                    {
                        if (q.Length == 1) { AddSchemaNames(items, named, ctx); return; }
                        if (q.Length == 3 || named.IsSchemaName(q[1])) { db = named; q = q.Skip(1).ToArray(); }
                    }
                }

                if (q.Length == 1 && db.IsSchemaName(q[0])) { AddTables(items, db, scope, ctx, s, q[0]); return; }
                if (q.Length == 2) table = db.FindTable(q[0], q[1]);
            }
            if (table == null) return;
            foreach (var c in table.Columns) items.Add(ColumnItem(table, c, null, ctx));
        }

        private static void AddExpression(List<Suggestion> items, SqlCompletionContext ctx, DbSchema schema, SqlCompletionSettings s)
        {
            var model = ctx.Model;
            var scope = ctx.Scope;

            // join conditions from foreign keys: JOIN Orders o ON |
            if (ctx.NearestClause == "on" && schema != null)
                AddJoinSuggestions(items, ctx, schema);

            // columns of every table in scope
            var resolved = new List<KeyValuePair<SqlSource, DbTable>>();
            foreach (var src in SqlModel.VisibleSources(scope))
            {
                var t = model.Resolve(src, schema);
                if (t != null) resolved.Add(new KeyValuePair<SqlSource, DbTable>(src, t));
            }

            var nameCounts = resolved.SelectMany(r => r.Value.Columns).GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            foreach (var r in resolved)
                foreach (var c in r.Value.Columns)
                {
                    bool qualify = s.Qualify == ColumnQualification.WhenMultipleSources ? resolved.Count > 1
                                 : s.Qualify == ColumnQualification.WhenAmbiguous && nameCounts[c.Name] > 1;
                    items.Add(ColumnItem(r.Value, c, qualify ? r.Key.Qualifier : null, ctx));
                }

            // aliases / table names you can type before a dot
            foreach (var src in SqlModel.VisibleSources(scope).Where(x => x.Kind == SourceKind.Table || x.Kind == SourceKind.Derived || x.Kind == SourceKind.Temp))
            {
                if (src.Qualifier == null) continue;
                items.Add(new Suggestion
                {
                    Display = src.Qualifier, Insert = Fit(ctx, Quote(src.Qualifier)), Filter = src.Qualifier,
                    Detail = src.Alias != null ? "alias for " + string.Join(".", src.Parts) : "table in this query",
                    Suffix = "alias", Kind = SuggestionKind.Alias, Rank = 2
                });
            }

            foreach (var v in model.Variables)
                items.Add(new Suggestion { Display = v, Insert = v, Filter = v, Detail = "variable / parameter used in this query", Suffix = "variable", Kind = SuggestionKind.Variable, Rank = 3 });

            foreach (var e in SqlVocabulary.CompletionFunctions) AddKeyword(items, e, ctx, s, SuggestionKind.Function, 5);
            foreach (var e in SqlVocabulary.CompletionOperators) AddKeyword(items, e, ctx, s, SuggestionKind.Operator, 6);
            foreach (var e in SqlVocabulary.CompletionKeywords) AddKeyword(items, e, ctx, s, SuggestionKind.Keyword, 7);
        }

        private static void AddJoinSuggestions(List<Suggestion> items, SqlCompletionContext ctx, DbSchema schema)
        {
            if (ctx.NearestClauseOffset < 0) return;
            var scope = ctx.Scope;
            // the JOIN this ON belongs to: the last join source introduced before the ON
            SqlSource joined = scope.Sources.Where(x => x.IsJoin && x.KeywordOffset < ctx.NearestClauseOffset).OrderBy(x => x.KeywordOffset).LastOrDefault();
            if (joined == null) return;
            var jt = ctx.Model.Resolve(joined, schema);
            if (jt == null) return;

            foreach (var other in scope.Sources.Where(x => x != joined && x.KeywordOffset < joined.KeywordOffset))
            {
                var ot = ctx.Model.Resolve(other, schema);
                if (ot == null) continue;
                string jq = Quote(joined.Qualifier), oq = Quote(other.Qualifier);

                foreach (var fk in jt.ForeignKeys.Where(f => Same(f.RefTable, ot.Name) && Same(f.RefSchema, ot.Schema)))
                    AddJoin(items, ctx, fk, jq, oq, jt.Name, ot.Name, joinedOwnsFk: true);
                foreach (var fk in ot.ForeignKeys.Where(f => Same(f.RefTable, jt.Name) && Same(f.RefSchema, jt.Schema)))
                    AddJoin(items, ctx, fk, oq, jq, ot.Name, jt.Name, joinedOwnsFk: false);
            }
        }

        private static void AddJoin(List<Suggestion> items, SqlCompletionContext ctx, DbForeignKey fk, string ownerQ, string refQ, string ownerTable, string refTable, bool joinedOwnsFk)
        {
            var pairs = new List<string>();
            for (int i = 0; i < fk.Columns.Count && i < fk.RefColumns.Count; i++)
                pairs.Add(ownerQ + "." + Quote(fk.Columns[i]) + " = " + refQ + "." + Quote(fk.RefColumns[i]));
            if (pairs.Count == 0) return;
            string cond = string.Join(" AND ", pairs);
            items.Add(new Suggestion
            {
                Display = cond, Insert = Fit(ctx, cond), Filter = cond,
                Detail = "foreign key " + ownerTable + " → " + refTable, Suffix = "join", Kind = SuggestionKind.Join, Rank = 0
            });
        }

        private static bool Same(string a, string b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);

        private static Suggestion ColumnItem(DbTable table, DbColumn c, string qualifier, SqlCompletionContext ctx)
        {
            string insert = qualifier != null ? Quote(qualifier) + "." + Quote(c.Name) : Quote(c.Name);
            return new Suggestion
            {
                Display = qualifier != null ? qualifier + "." + c.Name : c.Name,
                Insert = Fit(ctx, insert),
                Filter = c.Name,
                Detail = table.FullName + "." + c.Name + " — " + (string.IsNullOrEmpty(c.Type) ? "expression" : c.Type + (c.Nullable ? " NULL" : " NOT NULL")) + (c.Pk ? " · primary key" : ""),
                Suffix = string.IsNullOrEmpty(c.Type) ? "expression" : c.Type,
                Kind = SuggestionKind.Column,
                Rank = 1
            };
        }

        private static void AddKeyword(List<Suggestion> items, SqlVocabulary.Entry e, SqlCompletionContext ctx, SqlCompletionSettings s, SuggestionKind kind, int rank)
        {
            string text = ApplyCase(e.Name, ctx.Prefix, s.KeywordCase);
            string label = kind == SuggestionKind.Function ? "function" : kind == SuggestionKind.DataType ? "data type" : kind == SuggestionKind.Operator ? "operator" : "keyword";
            items.Add(new Suggestion { Display = text, Insert = text, Filter = e.Name, Kind = kind, Rank = rank, Detail = label, Suffix = label });
        }

        internal static string ApplyCase(string word, string typedPrefix, KeywordCase mode)
        {
            switch (mode)
            {
                case KeywordCase.Lower: return word.ToLowerInvariant();
                case KeywordCase.MatchTyped:
                    return typedPrefix.Length > 0 && typedPrefix == typedPrefix.ToLowerInvariant() ? word.ToLowerInvariant() : word.ToUpperInvariant();
                default: return word.ToUpperInvariant();
            }
        }

        /// <summary>Brackets an identifier when needed ("Order Details", [Order], 2ndTable).</summary>
        internal static string Quote(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            if (PlainIdentifier.IsMatch(name) && !Reserved.Contains(name)) return name;
            return "[" + name.Replace("]", "]]") + "]";
        }

        /// <summary>Inside "[abc" the user already typed the opening bracket, so insert the bare name and close it.</summary>
        private static string Fit(SqlCompletionContext ctx, string insert)
        {
            if (!ctx.InBracket) return insert;
            string bare = insert.Length >= 2 && insert[0] == '[' && insert[insert.Length - 1] == ']' ? insert.Substring(1, insert.Length - 2) : insert;
            return ctx.BracketTerminated ? bare : bare + "]";
        }
    }
}
