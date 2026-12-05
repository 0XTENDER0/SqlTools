using SqlTools.Schema;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SqlTools.Parsing
{
    internal enum ChangeKind
    {
        TableRemoved, TableAdded,
        ColumnRemoved, ColumnAdded, ColumnTypeChanged, ColumnNullabilityChanged, PrimaryKeyChanged,
        ProcedureRemoved, ProcedureAdded,
        DatabaseRemoved, DatabaseAdded
    }

    internal sealed class SchemaChange
    {
        public ChangeKind Kind;
        public string Database;
        public TableName Table;        // null for procedures and databases
        public string Column;
        public string Description;
        /// <summary>Probably makes existing SQL fail: something that was used is gone, or a column changed its type family.</summary>
        public bool Breaking;
        /// <summary>Whether SQL strings are looked up for this change.</summary>
        public bool HasUsages => Breaking && (Kind == ChangeKind.TableRemoved || Kind == ChangeKind.ColumnRemoved || Kind == ChangeKind.ColumnTypeChanged);
    }

    /// <summary>Compares two schemas (a saved baseline and the current one) table by table and column by column.</summary>
    internal static class SchemaDiff
    {
        public static List<SchemaChange> Compute(DbSchema baseline, DbSchema current)
        {
            var changes = new List<SchemaChange>();
            Compare(baseline, current, changes, false);

            var oldOthers = (baseline.Databases ?? new List<DbSchema>()).Where(d => d != null && d.DatabaseKnown).ToList();
            var newOthers = (current.Databases ?? new List<DbSchema>()).Where(d => d != null && d.DatabaseKnown).ToList();
            foreach (var o in oldOthers)
            {
                var n = newOthers.FirstOrDefault(x => x.MatchesDatabase(o.Database));
                if (n == null)
                    changes.Add(new SchemaChange { Kind = ChangeKind.DatabaseRemoved, Database = o.Database, Breaking = true, Description = "database '" + o.Database + "' is no longer in the schema (not loaded, or removed)" });
                else Compare(o, n, changes, true);
            }
            foreach (var n in newOthers)
                if (!oldOthers.Any(o => o.MatchesDatabase(n.Database)))
                    changes.Add(new SchemaChange { Kind = ChangeKind.DatabaseAdded, Database = n.Database, Description = "database '" + n.Database + "' was added to the schema" });

            return changes
                .OrderByDescending(c => c.Breaking)
                .ThenBy(c => c.Database ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Table?.Display ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Kind)
                .ThenBy(c => c.Column ?? "", StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string Key(string schema, string name) => (schema ?? "") + "." + name;

        private static void Compare(DbSchema oldS, DbSchema newS, List<SchemaChange> changes, bool otherDatabase)
        {
            string db = string.IsNullOrEmpty(oldS.Database) ? newS.Database : oldS.Database;
            string dbForNames = string.IsNullOrEmpty(db) ? null : db;

            var oldTables = oldS.Tables.ToDictionary(t => Key(t.Schema, t.Name), StringComparer.OrdinalIgnoreCase);
            var newTables = newS.Tables.ToDictionary(t => Key(t.Schema, t.Name), StringComparer.OrdinalIgnoreCase);

            foreach (var o in oldS.Tables)
            {
                string k = Key(o.Schema, o.Name);
                var name = TableName.From(o, otherDatabase ? dbForNames : null);
                if (!newTables.TryGetValue(k, out var n))
                {
                    var renamed = newS.Tables.Where(x => !oldTables.ContainsKey(Key(x.Schema, x.Name)) && SameColumnNames(o, x)).ToList();
                    string hint = renamed.Count == 1 ? " (probably renamed to '" + renamed[0].FullName + "')" : "";
                    changes.Add(new SchemaChange
                    {
                        Kind = ChangeKind.TableRemoved, Database = dbForNames, Table = name, Breaking = true,
                        Description = (o.IsView ? "view " : "table ") + "'" + o.FullName + "' was removed" + hint
                    });
                    continue;
                }
                CompareColumns(o, n, dbForNames, otherDatabase, changes);
            }

            foreach (var n in newS.Tables)
                if (!oldTables.ContainsKey(Key(n.Schema, n.Name)))
                    changes.Add(new SchemaChange
                    {
                        Kind = ChangeKind.TableAdded, Database = dbForNames, Table = TableName.From(n, otherDatabase ? dbForNames : null),
                        Description = (n.IsView ? "view " : "table ") + "'" + n.FullName + "' was added (" + n.Columns.Count + " columns)"
                    });

            var oldProcs = new HashSet<string>(oldS.Procedures.Select(p => Key(p.Schema, p.Name)), StringComparer.OrdinalIgnoreCase);
            var newProcs = new HashSet<string>(newS.Procedures.Select(p => Key(p.Schema, p.Name)), StringComparer.OrdinalIgnoreCase);
            foreach (var p in oldS.Procedures.Where(p => !newProcs.Contains(Key(p.Schema, p.Name))))
                changes.Add(new SchemaChange { Kind = ChangeKind.ProcedureRemoved, Database = dbForNames, Breaking = true, Description = "stored procedure '" + p.FullName + "' was removed (calls to procedures are not searched for)" });
            foreach (var p in newS.Procedures.Where(p => !oldProcs.Contains(Key(p.Schema, p.Name))))
                changes.Add(new SchemaChange { Kind = ChangeKind.ProcedureAdded, Database = dbForNames, Description = "stored procedure '" + p.FullName + "' was added" });
        }

        private static bool SameColumnNames(DbTable a, DbTable b) =>
            a.Columns.Count > 0 && a.Columns.Count == b.Columns.Count &&
            new HashSet<string>(a.Columns.Select(c => c.Name), StringComparer.OrdinalIgnoreCase).SetEquals(b.Columns.Select(c => c.Name));

        private static string BaseType(string type)
        {
            if (string.IsNullOrEmpty(type)) return "";
            int paren = type.IndexOf('(');
            return (paren >= 0 ? type.Substring(0, paren) : type).Trim().ToLowerInvariant();
        }

        private static void CompareColumns(DbTable o, DbTable n, string db, bool otherDatabase, List<SchemaChange> changes)
        {
            var name = TableName.From(n, otherDatabase ? db : null);
            var newCols = n.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
            var oldCols = o.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
            var added = n.Columns.Where(c => !oldCols.ContainsKey(c.Name)).ToList();
            var removed = o.Columns.Where(c => !newCols.ContainsKey(c.Name)).ToList();

            foreach (var r in removed)
            {
                string hint = "";
                var sameType = added.Where(a => string.Equals(a.Type, r.Type, StringComparison.OrdinalIgnoreCase)).ToList();
                string close = Fuzzy.Closest(r.Name, added.Select(a => a.Name));
                if (removed.Count == 1 && added.Count == 1) hint = " (probably renamed to '" + added[0].Name + "')";
                else if (close != null) hint = " (maybe renamed to '" + close + "')";
                else if (removed.Count > 0 && sameType.Count == 1 && removed.Count(x => string.Equals(x.Type, r.Type, StringComparison.OrdinalIgnoreCase)) == 1)
                    hint = " (maybe renamed to '" + sameType[0].Name + "', same type)";

                changes.Add(new SchemaChange
                {
                    Kind = ChangeKind.ColumnRemoved, Database = db, Table = name, Column = r.Name, Breaking = true,
                    Description = "column '" + n.FullName + "." + r.Name + "' (" + r.Type + ") was removed" + hint
                });
            }

            foreach (var a in added)
                changes.Add(new SchemaChange
                {
                    Kind = ChangeKind.ColumnAdded, Database = db, Table = name, Column = a.Name,
                    Description = "column '" + n.FullName + "." + a.Name + "' (" + a.Type + (a.Nullable ? "" : ", not null") + ") was added"
                });

            foreach (var oc in o.Columns)
            {
                if (!newCols.TryGetValue(oc.Name, out var nc)) continue;

                if (!string.Equals(oc.Type, nc.Type, StringComparison.OrdinalIgnoreCase))
                {
                    bool breaking = BaseType(oc.Type) != BaseType(nc.Type) || SqlTypes.KindOf(oc.Type) != SqlTypes.KindOf(nc.Type);
                    changes.Add(new SchemaChange
                    {
                        Kind = ChangeKind.ColumnTypeChanged, Database = db, Table = name, Column = oc.Name, Breaking = breaking,
                        Description = "column '" + n.FullName + "." + oc.Name + "' changed type from " + oc.Type + " to " + nc.Type
                    });
                }
                if (oc.Nullable != nc.Nullable)
                    changes.Add(new SchemaChange
                    {
                        Kind = ChangeKind.ColumnNullabilityChanged, Database = db, Table = name, Column = oc.Name,
                        Description = "column '" + n.FullName + "." + oc.Name + "' is now " + (nc.Nullable ? "nullable" : "not null")
                    });
                if (oc.Pk != nc.Pk)
                    changes.Add(new SchemaChange
                    {
                        Kind = ChangeKind.PrimaryKeyChanged, Database = db, Table = name, Column = oc.Name,
                        Description = "column '" + n.FullName + "." + oc.Name + "' " + (nc.Pk ? "is now part of the primary key" : "is no longer part of the primary key")
                    });
            }
        }
    }

    internal static class DriftReport
    {
        public static string Format(string baselineName, string currentName, DbSchema baseline, List<SchemaChange> changes,
                                    IReadOnlyList<SqlStringEntry> entries, int filesScanned, bool truncated)
        {
            var sb = new StringBuilder();
            var breaking = changes.Where(c => c.Breaking).ToList();
            var other = changes.Where(c => !c.Breaking).ToList();

            sb.AppendLine("Schema drift: " + baselineName + "  ->  " + currentName);
            if (changes.Count == 0)
            {
                sb.AppendLine("No differences in tables, columns, types or stored procedures.");
                return sb.ToString();
            }

            var affected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lookups = new Dictionary<SchemaChange, List<UsageMatch>>();
            foreach (var c in breaking.Where(c => c.HasUsages))
            {
                var matches = SqlUsageQuery.Find(entries, baseline, c.Table, c.Kind == ChangeKind.TableRemoved ? null : c.Column);
                lookups[c] = matches;
                foreach (var m in matches) affected.Add(m.Entry.File + "|" + m.Entry.Line + "|" + m.Entry.Col);
            }

            sb.AppendLine(breaking.Count + " breaking, " + other.Count + " other changes; " + affected.Count + " SQL strings use something that is gone or changed type.");
            sb.AppendLine();

            if (breaking.Count > 0) sb.AppendLine("BREAKING");
            foreach (var c in breaking)
            {
                sb.AppendLine("  " + Label(c) + c.Description);
                if (!lookups.TryGetValue(c, out var matches)) continue;
                if (matches.Count == 0) sb.AppendLine("      not used in the SQL strings found");
                else UsageReport.AppendLines(sb, matches, "      ");
            }

            if (other.Count > 0)
            {
                if (breaking.Count > 0) sb.AppendLine();
                sb.AppendLine("OTHER CHANGES");
                foreach (var c in other) sb.AppendLine("  " + Label(c) + c.Description);
            }

            sb.AppendLine();
            if (lookups.Count > 0)
                sb.AppendLine("Searched " + filesScanned + " .cs files on disk" + (truncated ? " (stopped at the file limit)" : "") +
                              ". Lines marked '?' use a bare column name that another table of the same query could own.");
            sb.AppendLine("Not covered: SQL built from variables, stored procedure bodies, views that use a changed column, calls to stored procedures, and code outside .cs files.");
            return sb.ToString();
        }

        private static string Label(SchemaChange c) => string.IsNullOrEmpty(c.Database) ? "" : "[" + c.Database + "] ";
    }
}
