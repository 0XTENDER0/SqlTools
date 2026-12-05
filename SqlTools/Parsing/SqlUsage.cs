using SqlTools.Schema;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SqlTools.Parsing
{
    /// <summary>A table as written in a query: "Users", "dbo.Users" or "Archive.dbo.Users". Missing parts are null.</summary>
    internal sealed class TableName
    {
        public string Database;
        public string Schema;
        public string Name;

        public string Display => string.Join(".", new[] { Database, Schema, Name }.Where(p => !string.IsNullOrEmpty(p)));

        /// <summary>Same table, treating a missing schema or database on either side as "any".</summary>
        public bool Matches(TableName other)
        {
            if (other == null || !Eq(Name, other.Name)) return false;
            if (!Blank(Schema) && !Blank(other.Schema) && !Eq(Schema, other.Schema)) return false;
            if (!Blank(Database) && !Blank(other.Database) && !Eq(Database, other.Database)) return false;
            return true;
        }

        public static TableName From(DbTable table, string database = null) =>
            new TableName { Database = database, Schema = table.Schema, Name = table.Name };

        private static bool Blank(string s) => string.IsNullOrEmpty(s);
        private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A table name inside a SQL string (virtual offsets of that string).</summary>
    internal sealed class TableUse
    {
        public TableName Name;
        public int Start;
        public int Length;
    }

    /// <summary>A column name inside a SQL string.</summary>
    internal sealed class ColumnUse
    {
        public string Column;
        /// <summary>The table, when the query says it (alias.Column, dbo.Users.Column). Null for a bare column name.</summary>
        public TableName Table;
        /// <summary>For a bare name: every real table the name could belong to.</summary>
        public TableName[] Candidates = new TableName[0];
        /// <summary>A bare name in a query whose own FROM has a single table: that table, unless the name is a correlated outer column.</summary>
        public bool Exclusive;
        public int Start;
        public int Length;
    }

    internal sealed class StringUsage
    {
        public readonly List<TableUse> Tables = new List<TableUse>();
        public readonly List<ColumnUse> Columns = new List<ColumnUse>();
        public bool IsEmpty => Tables.Count == 0 && Columns.Count == 0;
    }

    /// <summary>
    /// Lists the real tables and the columns a SQL string uses, without needing a schema: aliases are resolved, and a bare
    /// column name is attached to the tables it could belong to (the query layer narrows that down with a schema).
    /// Derived tables, CTEs, temp tables and system views are not "real" tables and are left out.
    /// </summary>
    internal static class SqlUsageExtractor
    {
        private static readonly HashSet<string> TriggerTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "inserted", "deleted" };
        private static readonly HashSet<string> SystemSchemas = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sys", "information_schema", "pg_catalog" };

        public static StringUsage Extract(SqlModel model)
        {
            var usage = new StringUsage();
            var real = new Dictionary<SqlSource, bool>();
            bool Real(SqlSource s)
            {
                if (!real.TryGetValue(s, out bool value)) real[s] = value = IsRealTable(model, s);
                return value;
            }

            foreach (var src in model.Sources)
            {
                if (!Real(src)) continue;
                usage.Tables.Add(new TableUse { Name = NameOf(src), Start = src.NameStart, Length = Math.Max(0, src.NameEnd - src.NameStart) });
            }

            foreach (var cr in model.ColumnRefs)
            {
                if (cr.Column == "*") continue;
                var src = SqlModel.FindSource(cr.Scope, cr.Qualifier);
                TableName table;
                if (src != null)
                {
                    if (!Real(src)) continue;
                    table = NameOf(src);
                }
                else if (cr.Qualifier != null && cr.Qualifier.Length == 2) table = new TableName { Schema = cr.Qualifier[0], Name = cr.Qualifier[1] };
                else continue;

                usage.Columns.Add(new ColumnUse { Column = cr.Column, Table = table, Start = cr.ColumnStart, Length = cr.ColumnLength });
            }

            AddBareColumns(model, usage, Real);
            return usage;
        }

        private static TableName NameOf(SqlSource src) => new TableName
        {
            Database = src.DatabaseIsDynamic ? null : src.Database,
            Schema = src.Parts.Length == 2 ? src.Parts[0] : null,
            Name = src.LastPart
        };

        private static bool IsRealTable(SqlModel model, SqlSource src)
        {
            if (src.Kind != SourceKind.Table || src.TrailingDot) return false;
            if (src.Parts.Length is 0 or > 2) return false;
            string name = src.LastPart;
            if (src.Parts.Length == 1 && (SqlModel.IsCte(src.Scope, name) || TriggerTables.Contains(name) || SystemSchemas.Contains(name))) return false;
            if (src.Parts.Length == 2 && SystemSchemas.Contains(src.Parts[0])) return false;
            // UPDATE u SET ... FROM Users u : the name after UPDATE is an alias declared in the FROM of the same statement
            if (src.Parts.Length == 1 && model.Sources.Any(o => !ReferenceEquals(o, src) && ReferenceEquals(o.Scope, src.Scope) &&
                    string.Equals(o.Alias, name, StringComparison.OrdinalIgnoreCase)))
                return false;
            return true;
        }

        // Same word filtering as the "no table has this column" check, minus everything that needs a schema.
        private static void AddBareColumns(SqlModel model, StringUsage usage, Func<SqlSource, bool> real)
        {
            var toks = model.Tokens;
            string text = model.Text;
            int n = toks.Count;
            if (n == 0) return;

            for (int i = 0; i < n; i++)
                if (toks[i].IsWord(text, "pivot") || toks[i].IsWord(text, "unpivot")) return;      // column names come from data

            var skip = new bool[n];
            for (int i = 0; i + 1 < n; i++)
            {
                if ((toks[i].IsWord(text, "with") || toks[i].IsWord(text, "option")) && toks[i + 1].IsOp(text, '('))
                {
                    int close = SqlSelectList.MatchParen(model, i + 1);
                    int end = close < 0 ? n - 1 : close;
                    for (int k = i; k <= end; k++) skip[k] = true;
                    if (end + 1 < n) skip[end + 1] = true;
                }
            }

            var byStart = new Dictionary<int, int>();
            for (int i = 0; i < n; i++) byStart[toks[i].Start] = i;
            foreach (var src in model.Sources)
            {
                foreach (int start in src.PartStarts) if (byStart.TryGetValue(start, out int idx)) skip[idx] = true;
                if (src.AliasToken >= 0 && src.AliasToken < n) skip[src.AliasToken] = true;
            }

            var cteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sc in model.Scopes)
                foreach (var cte in sc.Ctes.Values)
                {
                    cteNames.Add(cte.Name);
                    if (cte.ExplicitColumns != null) foreach (var c in cte.ExplicitColumns) cteNames.Add(c);
                }

            var aliasNames = model.AliasNames;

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
                    (i + 1 < n && toks[i + 1].Kind == TokenKind.Placeholder && toks[i + 1].Start == tk.End)) continue;

                string name = SqlModel.StripQuotes(tk.Text(text), model.RawQuotes);
                if (tk.Kind == TokenKind.Word)
                {
                    if (SqlVocabulary.Keywords.Contains(name) || SqlVocabulary.Operators.Contains(name) || SqlVocabulary.DataTypes.Contains(name) ||
                        SqlVocabulary.Functions.Contains(name) || SqlVocabulary.ClauseWords.Contains(name) || SqlDiagnosticsEngine.SafeWords.Contains(name)) continue;
                }
                if (aliasNames.Contains(name) || cteNames.Contains(name)) continue;

                var scope = model.ScopeAt(tk.Start);
                if (scope == null) continue;
                var root = scope;
                while (root.Parent != null) root = root.Parent;
                if (!SqlDiagnosticsEngine.JudgedStatements.Contains(root.FirstWord ?? "")) continue;
                if (SqlModel.VisibleSources(scope).Any(s => string.Equals(s.Qualifier, name, StringComparison.OrdinalIgnoreCase))) continue;

                // the innermost query has exactly one table and nothing else to take columns from: the name is that table's
                var inner = scope.Sources.Where(real).ToList();
                bool exclusive = inner.Count == 1 && scope.Sources.Count == 1;

                var candidates = new List<TableName>();
                foreach (var src in exclusive ? inner : SqlModel.VisibleSources(scope).Where(real))
                {
                    var t = NameOf(src);
                    if (!candidates.Any(c => string.Equals(c.Display, t.Display, StringComparison.OrdinalIgnoreCase))) candidates.Add(t);
                }
                if (candidates.Count == 0) continue;

                usage.Columns.Add(new ColumnUse
                {
                    Column = name,
                    Candidates = candidates.ToArray(),
                    Exclusive = exclusive,
                    Start = tk.Start,
                    Length = tk.Length
                });
            }
        }
    }

    // ----------------------------------------------------------------------------------------------------

    internal struct FilePos
    {
        public int Line;      // 1-based
        public int Col;       // 1-based
        public FilePos(int line, int col) { Line = line; Col = col; }
    }

    /// <summary>One SQL string found in a source file, with what it uses and where (file positions, 1-based).</summary>
    internal sealed class SqlStringEntry
    {
        public string File;
        public int Line;
        public int Col;
        public string Preview;
        public string ResultType;
        public TableUse[] Tables = new TableUse[0];
        public FilePos[] TablePos = new FilePos[0];
        public ColumnUse[] Columns = new ColumnUse[0];
        public FilePos[] ColumnPos = new FilePos[0];
    }

    internal sealed class UsageMatch
    {
        public SqlStringEntry Entry;
        public int Line;
        public int Col;
        /// <summary>False when a bare column name could belong to another table of the same query.</summary>
        public bool Certain;
    }

    internal static class SqlUsageQuery
    {
        /// <summary>
        /// Where the table (or, with <paramref name="column"/>, the column of that table) is used. A schema, when given,
        /// settles bare column names that several tables of the query could own.
        /// </summary>
        public static List<UsageMatch> Find(IEnumerable<SqlStringEntry> entries, DbSchema schema, TableName table, string column)
        {
            var result = new List<UsageMatch>();
            if (table == null || string.IsNullOrEmpty(table.Name)) return result;

            foreach (var e in entries)
            {
                if (string.IsNullOrEmpty(column))
                {
                    for (int i = 0; i < e.Tables.Length; i++)
                        if (Same(e.Tables[i].Name, table, schema))
                            result.Add(new UsageMatch { Entry = e, Line = e.TablePos[i].Line, Col = e.TablePos[i].Col, Certain = true });
                }
                else
                {
                    for (int i = 0; i < e.Columns.Length; i++)
                    {
                        var c = e.Columns[i];
                        if (!string.Equals(c.Column, column, StringComparison.OrdinalIgnoreCase)) continue;
                        bool? certain = Attribute(c, schema, table);
                        if (certain == null) continue;
                        result.Add(new UsageMatch { Entry = e, Line = e.ColumnPos[i].Line, Col = e.ColumnPos[i].Col, Certain = certain.Value });
                    }
                }
            }
            return result.OrderBy(m => m.Entry.File, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Line).ThenBy(m => m.Col).ToList();
        }

        private static bool? Attribute(ColumnUse c, DbSchema schema, TableName target)
        {
            if (c.Table != null) return Same(c.Table, target, schema) ? true : (bool?)null;
            if (!c.Candidates.Any(t => Same(t, target, schema))) return null;
            var others = c.Candidates.Where(t => !Same(t, target, schema)).ToList();

            if (c.Exclusive)
            {
                // a schema that knows the table but not the column says the name is something else (a correlated outer column)
                var own = Lookup(schema, c.Candidates.First(t => Same(t, target, schema)));
                return own != null && own.FindColumn(c.Column) == null ? false : true;
            }
            if (others.Count == 0) return true;
            if (schema == null) return false;
            foreach (var other in others)
            {
                var known = Lookup(schema, other);
                if (known == null || known.FindColumn(c.Column) != null) return false;
            }
            return true;
        }

        /// <summary>
        /// Same table? A name written without a schema ("Users") means the default schema, which the schema tells us;
        /// without one we can only compare what is written.
        /// </summary>
        private static bool Same(TableName used, TableName target, DbSchema schema)
        {
            if (!used.Matches(target)) return false;
            if (schema == null || !string.IsNullOrEmpty(used.Schema) || string.IsNullOrEmpty(target.Schema)) return true;
            var known = Lookup(schema, used);
            return known == null || string.Equals(known.Schema, target.Schema, StringComparison.OrdinalIgnoreCase);
        }

        internal static DbTable Lookup(DbSchema schema, TableName name)
        {
            if (schema == null || name == null) return null;
            var target = string.IsNullOrEmpty(name.Database) ? schema : schema.ForDatabase(name.Database);
            return target?.FindTable(name.Schema, name.Name);
        }
    }

    /// <summary>Turns what a person typed ("dbo.Users.Email", "Users") into a table and an optional column.</summary>
    internal static class UsageTarget
    {
        public static bool TryParse(string input, DbSchema schema, out TableName table, out string column, out string error)
        {
            table = null; column = null; error = null;
            var parts = Split(input);
            if (parts.Count == 0 || parts.Any(p => p.Length == 0) || parts.Count > 4)
            {
                error = "Type a table (Users, dbo.Users) or a column (Users.Email, dbo.Users.Email).";
                return false;
            }

            switch (parts.Count)
            {
                case 1:
                    table = new TableName { Name = parts[0] };
                    break;
                case 2:
                    if (IsSchemaPart(parts[0], schema)) table = new TableName { Schema = parts[0], Name = parts[1] };
                    else { table = new TableName { Name = parts[0] }; column = parts[1]; }
                    break;
                case 3:
                    if (IsDatabasePart(parts[0], schema)) table = new TableName { Database = parts[0], Schema = parts[1], Name = parts[2] };
                    else { table = new TableName { Schema = parts[0], Name = parts[1] }; column = parts[2]; }
                    break;
                default:
                    table = new TableName { Database = parts[0], Schema = parts[1], Name = parts[2] };
                    column = parts[3];
                    break;
            }
            return true;
        }

        // with a schema we know which first parts are schema names; without one, only the usual default schemas count
        private static bool IsSchemaPart(string part, DbSchema schema) =>
            schema != null && schema.Tables.Count > 0 ? schema.IsSchemaName(part) : DefaultLike(part);

        private static bool DefaultLike(string part) =>
            part.Equals("dbo", StringComparison.OrdinalIgnoreCase) || part.Equals("public", StringComparison.OrdinalIgnoreCase) || part.Equals("main", StringComparison.OrdinalIgnoreCase);

        private static bool IsDatabasePart(string part, DbSchema schema) =>
            schema != null && !schema.IsSchemaName(part) && schema.ForDatabase(part) != null;

        private static List<string> Split(string input)
        {
            var parts = new List<string>();
            if (string.IsNullOrWhiteSpace(input)) return parts;
            var sb = new StringBuilder();
            bool bracket = false;
            foreach (char ch in input.Trim())
            {
                if (ch == '[') { bracket = true; continue; }
                if (ch == ']') { bracket = false; continue; }
                if (ch == '.' && !bracket) { parts.Add(sb.ToString().Trim()); sb.Clear(); continue; }
                sb.Append(ch);
            }
            parts.Add(sb.ToString().Trim());
            return parts;
        }
    }

    internal static class UsageReport
    {
        private const int MaxLinesPerGroup = 200;

        /// <summary>Output-window lines: "path(line,col): text" is clickable in Visual Studio.</summary>
        public static string Line(UsageMatch m) =>
            m.Entry.File + "(" + m.Line + "," + m.Col + "): " + (m.Certain ? "" : "? ") + m.Entry.Preview;

        public static string FormatUsages(string targetDisplay, List<UsageMatch> matches, int filesScanned, bool truncated, string notes)
        {
            var sb = new StringBuilder();
            int files = matches.Select(m => m.Entry.File).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            int possible = matches.Count(m => !m.Certain);

            sb.AppendLine("SQL usages of " + targetDisplay + ": " + (matches.Count == 0 ? "none found" : matches.Count + " in " + files + (files == 1 ? " file" : " files")) +
                          (possible > 0 ? " (" + possible + " marked '?': a bare column name that another table of the same query could own)" : "") + ".");
            AppendLines(sb, matches, "  ");
            sb.AppendLine("Searched " + filesScanned + " .cs files on disk" + (truncated ? " (stopped at the file limit)" : "") +
                          "; unsaved editor changes are not included, and SQL built from variables is only seen in the parts that are string literals.");
            if (!string.IsNullOrEmpty(notes)) sb.AppendLine(notes);
            return sb.ToString();
        }

        public static void AppendLines(StringBuilder sb, List<UsageMatch> matches, string indent)
        {
            int shown = 0;
            foreach (var m in matches)
            {
                if (++shown > MaxLinesPerGroup) { sb.AppendLine(indent + "... " + (matches.Count - MaxLinesPerGroup) + " more"); break; }
                sb.AppendLine(indent + Line(m));
            }
        }

        public static string Preview(string sql)
        {
            var sb = new StringBuilder();
            bool space = false;
            foreach (char ch in sql ?? "")
            {
                if (char.IsWhiteSpace(ch) || char.IsControl(ch)) { space = sb.Length > 0; continue; }
                if (space) { sb.Append(' '); space = false; }
                sb.Append(ch);
                if (sb.Length >= 110) { sb.Append("..."); break; }
            }
            return sb.ToString();
        }
    }
}
