using SqlTools.Schema;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlTools.Parsing
{
    internal sealed class AddPropertyRequest
    {
        public string TypeName;
        public string Column;
        public string CSharpType;
    }
    /// <summary>A one-click correction offered for a diagnostic (Ctrl+. in the editor).</summary>
    internal sealed class SqlFix
    {
        public string Title;
        /// <summary>Range to replace: virtual offsets, or editor positions when <see cref="InBuffer"/> is set.</summary>
        public int Start;
        public int Length;
        public string Text;
        public bool InBuffer;
        public AddPropertyRequest AddProperty;
    }

    internal sealed class SqlDiagnostic
    {
        public int Start;      // virtual offsets
        public int Length;
        public string Message;
        /// <summary>Editor range for problems that live in the C# around the SQL (the {expression} of a hole). -1 = use Start/Length.</summary>
        public int BufferStart = -1;
        public int BufferLength;
        public List<SqlFix> Fixes = new List<SqlFix>();
        public bool IsSyntax;
    }

    internal sealed class ResolvedSymbol
    {
        public DbTable Table;
        public DbColumn Column;
        public int Start;
        public int Length;
        public string Alias;      // set when hovering a table that was aliased
        public string AlsoIn;     // unqualified column that exists in more than one table of the query
    }

    internal sealed class DiagnosticOptions
    {
        public static readonly DiagnosticOptions Default = new DiagnosticOptions();
        /// <summary> Determines whether ambiguous columns are detected. </summary>
        public bool CheckAmbiguousColumns = true;
        /// <summary>Flag bare column names that no table in the query has (only when everything in scope is known).</summary>
        public bool CheckUnqualifiedColumns = true;
    }

    /// <summary>Finds the schema column a token in the SQL refers to.</summary>
    internal static class ColumnResolver
    {
        public static DbColumn Resolve(SqlModel model, DbSchema schema, int tokenIndex, out DbTable table)
        {
            table = null;
            var toks = model.Tokens;
            if (schema == null || tokenIndex < 0 || tokenIndex >= toks.Count) return null;
            var tk = toks[tokenIndex];
            if (tk.Kind is not TokenKind.Word and not TokenKind.QuotedIdentifier) return null;
            string text = model.Text;

            if (tokenIndex > 0 && toks[tokenIndex - 1].IsOp(text, '.'))
            {
                var cr = model.ColumnRefs.FirstOrDefault(c => c.ColumnStart == tk.Start);
                if (cr == null) return null;
                var src = SqlModel.FindSource(cr.Scope, cr.Qualifier);
                table = model.Resolve(src, schema) ?? (src == null && cr.Qualifier.Length == 2 ? schema.FindTable(cr.Qualifier[0], cr.Qualifier[1]) : null);
                return table?.FindColumn(cr.Column);
            }

            if (tokenIndex + 1 < toks.Count && (toks[tokenIndex + 1].IsOp(text, '.') || toks[tokenIndex + 1].IsOp(text, '('))) return null;

            string name = SqlModel.StripQuotes(tk.Text(text), model.RawQuotes);
            if (tk.Kind == TokenKind.Word && SqlVocabulary.ClauseWords.Contains(name)) return null;

            foreach (var src in SqlModel.VisibleSources(model.ScopeAt(tk.Start)))
            {
                var t = model.Resolve(src, schema);
                var col = t?.FindColumn(name);
                if (col != null) { table = t; return col; }
            }
            return null;
        }
    }

    internal static class SqlDiagnosticsEngine
    {
        private static readonly HashSet<string> SystemSchemas = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "sys", "information_schema", "pg_catalog", "master", "tempdb", "msdb", "model"
        };

        private static readonly HashSet<string> TriggerTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "inserted", "deleted" };

        // Only plain data statements are judged for unqualified column names; DDL, cursors, MERGE, control flow are not.
        internal static readonly HashSet<string> JudgedStatements = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "select", "with", "update", "delete", "insert"
        };

        // Words that are neither columns nor in the keyword lists: date parts, hints, window frames, FOR XML/JSON options...
        internal static readonly HashSet<string> SafeWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "yy", "yyyy", "qq", "q", "mm", "m", "dy", "y", "dd", "d", "wk", "ww", "hh", "mi", "n", "ss", "s", "ms", "mcs", "ns",
            "year", "quarter", "month", "dayofyear", "day", "week", "weekday", "hour", "minute", "second", "millisecond", "microsecond", "nanosecond",
            "partition", "unbounded", "preceding", "following", "row", "ties", "within", "auto", "json", "path", "raw", "explicit",
            "elements", "xmlschema", "root", "type", "recompile", "maxdop", "optimize", "unknown", "fast", "nulls", "escape", "at", "zone",
            "rowlock", "updlock", "holdlock", "readpast", "tablock", "tablockx", "xlock", "forceseek", "forcescan", "readcommitted",
            "serializable", "snapshot", "uncommitted", "committed", "nowait", "paglock", "readuncommitted", "repeatableread",
            "without_array_wrapper", "include_null_values", "value", "ordinality", "max", "cube", "rollup", "sets", "lateral",
            "scalar", "collate", "ignore", "replace", "default"
        };

        /// <summary>
        /// Flags only what we are sure about: a plain table/view name that is not in the schema, "alias.column" where
        /// the alias is a known table and the column is not, and (conservatively) bare column names that nothing in
        /// the query has.
        /// </summary>
        public static List<SqlDiagnostic> Check(SqlModel model, DbSchema schema, DiagnosticOptions options = null)
        {
            options = options ?? DiagnosticOptions.Default;
            var result = new List<SqlDiagnostic>();
            if (schema == null || schema.Tables.Count == 0) return result;

            foreach (var src in model.Sources)
            {
                if (src.Kind != SourceKind.Table || src.TrailingDot) continue;
                if (src.Parts.Length is 0 or > 2) continue;
                if (src.Parts.Length == 1 && (SqlModel.IsCte(src.Scope, src.Parts[0]) || TriggerTables.Contains(src.Parts[0]))) continue;
                if (src.Parts.Length == 2 && SystemSchemas.Contains(src.Parts[0])) continue;
                if (src.Parts.Length == 1 && SystemSchemas.Contains(src.Parts[0])) continue;
                // UPDATE u SET ... FROM Users u : the name after UPDATE is an alias declared in the FROM of the same statement
                if (src.Parts.Length == 1 && model.Sources.Any(o => !ReferenceEquals(o, src) && ReferenceEquals(o.Scope, src.Scope) &&
                        string.Equals(o.Alias, src.Parts[0], StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                // Archive.dbo.X: judge it against that database's schema if we have one; for a database we know nothing
                // about we can't judge. {hole}.dbo.X is assumed to be our own database.
                var target = schema;
                if (src.Database != null && !src.DatabaseIsDynamic)
                {
                    target = schema.ForDatabase(src.Database);
                    if (target == null || target.Tables.Count == 0) continue;
                }

                if (target.FindTable(src.Parts) != null) continue;
                if (ReferenceEquals(target, schema) && (src.Database == null || src.DatabaseIsDynamic) &&
                        schema.FindTableInOtherDatabases(src.Parts) != null)
                {
                    continue;
                }
                // "dbo.Usres": point at the table part; "Foo.Users" with unknown schema: point at the schema part.
                int partIndex = src.Parts.Length - 1;
                bool schemaPart = src.Parts.Length == 2 && !target.IsSchemaName(src.Parts[0]);
                if (schemaPart) partIndex = 0;

                string bad = src.Parts[partIndex];
                string suggestion = schemaPart
                    ? Fuzzy.Closest(bad, target.Tables.Select(t => t.Schema).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase))
                    : Fuzzy.Closest(bad, (src.Parts.Length == 2 ? target.TablesInSchema(src.Parts[0]) : target.Tables).Select(t => t.Name).Distinct(StringComparer.OrdinalIgnoreCase));

                string what = schemaPart ? "schema" : "table or view";
                var d = new SqlDiagnostic
                {
                    Start = src.PartStarts[partIndex],
                    Length = src.PartLengths[partIndex],
                    Message = "Unknown " + what + " '" + bad + "'." + (suggestion != null ? " Did you mean '" + suggestion + "'?" : "")
                };
                AddRenameFix(model, d, suggestion);
                result.Add(d);
            }

            foreach (var cr in model.ColumnRefs)
            {
                if (cr.Column == "*") continue;
                var src = SqlModel.FindSource(cr.Scope, cr.Qualifier);
                var table = model.Resolve(src, schema);
                if (table == null)
                {
                    // schema.table.column written out in full
                    if (src == null && cr.Qualifier.Length == 2) table = schema.FindTable(cr.Qualifier[0], cr.Qualifier[1]);
                    if (table == null) continue;
                }
                if (table.Partial || table.Columns.Count == 0 || table.FindColumn(cr.Column) != null) continue;

                string suggestion = Fuzzy.Closest(cr.Column, table.Columns.Select(c => c.Name));
                var d = new SqlDiagnostic
                {
                    Start = cr.ColumnStart,
                    Length = cr.ColumnLength,
                    Message = "'" + table.FullName + "' has no column '" + cr.Column + "'." + (suggestion != null ? " Did you mean '" + suggestion + "'?" : "")
                };
                AddRenameFix(model, d, suggestion);
                result.Add(d);
            }

            if (options.CheckUnqualifiedColumns) CheckUnqualified(model, schema, result, options);
            return result;
        }

        private static void AddRenameFix(SqlModel model, SqlDiagnostic d, string suggestion)
        {
            if (suggestion == null) return;
            string token = model.Text.Substring(d.Start, d.Length);
            string replacement = token.StartsWith("[", StringComparison.Ordinal)
                ? "[" + suggestion.Replace("]", "]]") + "]"
                : SqlCompletionEngine.Quote(suggestion);
            d.Fixes.Add(new SqlFix { Title = "Change to '" + suggestion + "'", Start = d.Start, Length = d.Length, Text = replacement });
        }

        // ------------------------------------------------------------------------------------------------
        // Bare column names
        // ------------------------------------------------------------------------------------------------

        private static void CheckUnqualified(SqlModel model, DbSchema schema, List<SqlDiagnostic> result, DiagnosticOptions options)
        {
            var toks = model.Tokens;
            string text = model.Text;
            int n = toks.Count;
            if (n == 0) return;

            for (int i = 0; i < n; i++)
                if (toks[i].IsWord(text, "pivot") || toks[i].IsWord(text, "unpivot")) return;      // column names come from data

            bool judgeAmbiguity = options.CheckAmbiguousColumns && !toks.Any(t => t.IsWord(text, "using"));   // JOIN ... USING (col) makes a bare name legal
            var skip = new bool[n];

            // WITH (NOLOCK, INDEX(ix)) table hints and OPTION (...) query hints
            for (int i = 0; i + 1 < n; i++)
            {
                if ((toks[i].IsWord(text, "with") || toks[i].IsWord(text, "option")) && toks[i + 1].IsOp(text, '('))
                {
                    int close = SqlSelectList.MatchParen(model, i + 1);
                    int end = close < 0 ? n - 1 : close;
                    for (int k = i; k <= end; k++) skip[k] = true;
                    if (end + 1 < n) skip[end + 1] = true;           // an alias written after the hint
                }
            }

            // names that belong to table references: dbo.Users u
            var byStart = new Dictionary<int, int>();
            for (int i = 0; i < n; i++) byStart[toks[i].Start] = i;
            foreach (var src in model.Sources)
            {
                foreach (int start in src.PartStarts) if (byStart.TryGetValue(start, out int idx)) skip[idx] = true;
                if (src.AliasToken >= 0 && src.AliasToken < n) skip[src.AliasToken] = true;
            }

            var cteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sc in model.Scopes)
            {
                foreach (var cte in sc.Ctes.Values)
                {
                    cteNames.Add(cte.Name);
                    if (cte.ExplicitColumns != null) foreach (var c in cte.ExplicitColumns) cteNames.Add(c);
                }
            }

            var aliasNames = model.AliasNames;
            var tablesByScope = new Dictionary<SqlScope, List<DbTable>>();

            for (int i = 0; i < n; i++)
            {
                if (skip[i]) continue;
                var tk = toks[i];
                if (tk.Kind is not TokenKind.Word and not TokenKind.QuotedIdentifier) continue;
                if (i > 0 && toks[i - 1].IsOp(text, '.')) continue;
                if (i + 1 < n && (toks[i + 1].IsOp(text, '.') || toks[i + 1].IsOp(text, '('))) continue;
                if (i > 0 && toks[i - 1].Kind == TokenKind.Word &&
                    (toks[i - 1].IsWord(text, "as") || toks[i - 1].IsWord(text, "collate") || toks[i - 1].IsWord(text, "exec") ||
                     toks[i - 1].IsWord(text, "execute") || toks[i - 1].IsWord(text, "into"))) continue;
                if ((i > 0 && toks[i - 1].Kind == TokenKind.Placeholder && toks[i - 1].End == tk.Start) ||
                    (i + 1 < n && toks[i + 1].Kind == TokenKind.Placeholder && toks[i + 1].Start == tk.End)) continue;      // Col_{suffix}

                string name = SqlModel.StripQuotes(tk.Text(text), model.RawQuotes);
                if (tk.Kind == TokenKind.Word)
                {
                    if (SqlVocabulary.Keywords.Contains(name) || SqlVocabulary.Operators.Contains(name) || SqlVocabulary.DataTypes.Contains(name) ||
                        SqlVocabulary.Functions.Contains(name) || SqlVocabulary.ClauseWords.Contains(name) || SafeWords.Contains(name)) continue;
                }
                if (aliasNames.Contains(name) || cteNames.Contains(name)) continue;

                var scope = model.ScopeAt(tk.Start);
                if (scope == null) continue;
                var root = scope;
                while (root.Parent != null) root = root.Parent;
                if (!JudgedStatements.Contains(root.FirstWord ?? "")) continue;

                if (!tablesByScope.TryGetValue(scope, out var tables))
                {
                    tables = ScopeTables(model, schema, scope);
                    tablesByScope[scope] = tables;
                }
                if (tables == null) continue;

                if (SqlModel.VisibleSources(scope).Any(s => string.Equals(s.Qualifier, name, StringComparison.OrdinalIgnoreCase))) continue;
                // count only the sources of the innermost scope: an outer table does not make an inner column ambiguous
                var owners = new List<SqlSource>();
                foreach (var src in scope.Sources)
                    if (model.Resolve(src, schema)?.FindColumn(name) != null) owners.Add(src);

                if (owners.Count > 1 && judgeAmbiguity && (root.FirstWord == "select" || root.FirstWord == "with"))
                {
                    var amb = new SqlDiagnostic
                    {
                        Start = tk.Start,
                        Length = tk.Length,
                        Message = "'" + name + "' exists in several tables of this query (" + string.Join(", ", owners.Select(o => o.Qualifier)) +
                                  "); SQL Server rejects it as ambiguous. Put the alias in front."
                    };
                    foreach (var o in owners.Where(o => o.Qualifier != null))
                    {
                        amb.Fixes.Add(new SqlFix
                        {
                            Title = "Use '" + o.Qualifier + "." + name + "'",
                            Start = tk.Start,
                            Length = tk.Length,
                            Text = SqlCompletionEngine.Quote(o.Qualifier) + "." + tk.Text(text)
                        });
                    }

                    result.Add(amb);
                    continue;
                }
                if (owners.Count > 0 || tables.Any(t => t.FindColumn(name) != null)) continue;

                string suggestion = Fuzzy.Closest(name, tables.SelectMany(t => t.Columns).Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase));
                var d = new SqlDiagnostic
                {
                    Start = tk.Start,
                    Length = tk.Length,
                    Message = "No table in this query has a column '" + name + "'." + (suggestion != null ? " Did you mean '" + suggestion + "'?" : "")
                };
                AddRenameFix(model, d, suggestion);
                result.Add(d);
            }
        }

        /// <summary>All tables visible from a scope, or null unless every one of them is fully known.</summary>
        private static List<DbTable> ScopeTables(SqlModel model, DbSchema schema, SqlScope scope)
        {
            var list = new List<DbTable>();
            foreach (var src in SqlModel.VisibleSources(scope))
            {
                var t = model.Resolve(src, schema);
                if (t == null || t.Partial) return null;
                list.Add(t);
            }
            return list.Count == 0 ? null : list;
        }

        // ------------------------------------------------------------------------------------------------
        // Hover
        // ------------------------------------------------------------------------------------------------

        /// <summary>What is under the caret (for hover info): a known table name or a column.</summary>
        public static ResolvedSymbol Resolve(SqlModel model, DbSchema schema, int offset)
        {
            if (schema == null) return null;

            foreach (var cr in model.ColumnRefs)
            {
                if (offset < cr.ColumnStart || offset > cr.ColumnStart + cr.ColumnLength) continue;
                var src = SqlModel.FindSource(cr.Scope, cr.Qualifier);
                var table = model.Resolve(src, schema) ?? (cr.Qualifier.Length == 2 ? schema.FindTable(cr.Qualifier[0], cr.Qualifier[1]) : null);
                var col = table?.FindColumn(cr.Column);
                if (col != null) return new ResolvedSymbol { Table = table, Column = col, Start = cr.ColumnStart, Length = cr.ColumnLength };
            }

            foreach (var src in model.Sources)
            {
                for (int i = 0; i < src.PartStarts.Length; i++)
                {
                    if (offset < src.PartStarts[i] || offset > src.PartStarts[i] + src.PartLengths[i]) continue;
                    var table = model.Resolve(src, schema);
                    if (table != null)
                        return new ResolvedSymbol { Table = table, Start = src.NameStart, Length = src.NameEnd - src.NameStart, Alias = src.Alias };
                }
            }

            // a qualifier that is an alias: hovering the "u" in "u.Name"
            foreach (var cr in model.ColumnRefs)
            {
                if (offset < cr.QualifierStart || offset > cr.QualifierEnd) continue;
                var src = SqlModel.FindSource(cr.Scope, cr.Qualifier);
                var table = model.Resolve(src, schema);
                if (table != null)
                    return new ResolvedSymbol { Table = table, Start = cr.QualifierStart, Length = cr.QualifierEnd - cr.QualifierStart, Alias = src.Alias };
            }
            return ResolveUnqualifiedColumn(model, schema, offset);
        }

        /// <summary>Hover on a bare column name: SELECT fk_bank_lfd_nr FROM lieferantenabrechnung</summary>
        private static ResolvedSymbol ResolveUnqualifiedColumn(SqlModel model, DbSchema schema, int offset)
        {
            var toks = model.Tokens;
            for (int i = 0; i < toks.Count; i++)
            {
                var tk = toks[i];
                if (offset < tk.Start || offset >= tk.End) continue;
                if (tk.Kind is not TokenKind.Word and not TokenKind.QuotedIdentifier) return null;
                if (i > 0 && toks[i - 1].IsOp(model.Text, '.')) return null;
                if (i + 1 < toks.Count && (toks[i + 1].IsOp(model.Text, '.') || toks[i + 1].IsOp(model.Text, '('))) return null;

                string name = SqlModel.StripQuotes(tk.Text(model.Text), model.RawQuotes);
                if (tk.Kind == TokenKind.Word && SqlVocabulary.ClauseWords.Contains(name)) return null;

                DbTable first = null; DbColumn firstCol = null;
                var others = new List<string>();
                foreach (var src in SqlModel.VisibleSources(model.ScopeAt(offset)))
                {
                    var table = model.Resolve(src, schema);
                    var col = table?.FindColumn(name);
                    if (col == null) continue;
                    if (first == null) { first = table; firstCol = col; }
                    else if (!ReferenceEquals(first, table) && !others.Contains(table.FullName)) others.Add(table.FullName);
                }
                if (first == null) return null;
                return new ResolvedSymbol
                {
                    Table = first,
                    Column = firstCol,
                    Start = tk.Start,
                    Length = tk.Length,
                    AlsoIn = others.Count == 0 ? null : string.Join(", ", others)
                };
            }
            return null;
        }
    }
}
