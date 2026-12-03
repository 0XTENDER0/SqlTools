using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SqlTools.Schema
{
    /// <summary>Reads table/column/foreign-key/procedure metadata from SQL Server. Read-only catalog queries.</summary>
    internal static class SchemaLoader
    {
        private const string ColumnsQuery = @"
SELECT s.name, o.name, CASE WHEN o.type = 'V' THEN 1 ELSE 0 END, c.name, ty.name, c.max_length, c.precision, c.scale, c.is_nullable,
       CASE WHEN pk.column_id IS NULL THEN 0 ELSE 1 END
FROM sys.objects o
JOIN sys.schemas s ON s.schema_id = o.schema_id
JOIN sys.columns c ON c.object_id = o.object_id
JOIN sys.types ty ON ty.user_type_id = c.user_type_id
LEFT JOIN (SELECT ic.object_id, ic.column_id
           FROM sys.index_columns ic
           JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
           WHERE i.is_primary_key = 1) pk ON pk.object_id = c.object_id AND pk.column_id = c.column_id
WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0
ORDER BY s.name, o.name, c.column_id;";

        private const string ForeignKeysQuery = @"
SELECT fk.object_id, ps.name, po.name, pc.name, rs.name, ro.name, rc.name
FROM sys.foreign_keys fk
JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
JOIN sys.objects po ON po.object_id = fk.parent_object_id
JOIN sys.schemas ps ON ps.schema_id = po.schema_id
JOIN sys.columns pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
JOIN sys.objects ro ON ro.object_id = fk.referenced_object_id
JOIN sys.schemas rs ON rs.schema_id = ro.schema_id
JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
ORDER BY fk.object_id, fkc.constraint_column_id;";

        private const string ProceduresQuery = @"
SELECT s.name, p.name
FROM sys.procedures p
JOIN sys.schemas s ON s.schema_id = p.schema_id
WHERE p.is_ms_shipped = 0
ORDER BY s.name, p.name;";

        /// <summary>
        /// Reads the database of the connection string and, over the same connection, the catalogs of
        /// <paramref name="extraDatabases"/> (they end up in <see cref="DbSchema.Databases"/>). An extra database that cannot be
        /// read (no permission, wrong name) is reported in <see cref="DbSchema.Notes"/> and does not fail the whole load.
        /// </summary>
        public static async Task<DbSchema> LoadSqlServerAsync(string connectionString, IEnumerable<string> extraDatabases = null)
        {
            var builder = new SqlConnectionStringBuilder(connectionString);
            if (builder.ConnectTimeout is 0 or > 15) builder.ConnectTimeout = 15;
            builder.ApplicationName = "SqlTools schema reader";

            DbSchema schema;
            var notes = new StringBuilder();

            using (var conn = new SqlConnection(builder.ConnectionString))
            {
                await conn.OpenAsync().ConfigureAwait(false);

                schema = await ReadCatalogAsync(conn, null).ConfigureAwait(false);
                schema.Origin = "database " + builder.InitialCatalog;
                schema.Database = builder.InitialCatalog;

                foreach (var name in (extraDatabases ?? Enumerable.Empty<string>())
                             .Where(n => !string.IsNullOrWhiteSpace(n) && !string.Equals(n.Trim(), builder.InitialCatalog, StringComparison.OrdinalIgnoreCase))
                             .Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        var other = await ReadCatalogAsync(conn, name).ConfigureAwait(false);
                        other.Origin = "database " + name;
                        other.Database = name;
                        schema.Databases.Add(other);
                    }
                    catch (Exception ex)
                    {
                        notes.AppendLine("Could not read database '" + name + "': " + ex.Message);
                    }
                }
            }

            schema.Notes = notes.Length == 0 ? null : notes.ToString().TrimEnd();
            schema.BuildIndex();
            return schema;
        }
        /// <summary>
        /// Loads every connection string. The first that works is the main schema; the databases of the others
        /// (and their own extra databases) are added to <see cref="DbSchema.Databases"/>, keyed by Initial Catalog.
        /// A connection that fails is reported in <see cref="DbSchema.Notes"/> and does not fail the whole load.
        /// </summary>
        public static async Task<DbSchema> LoadManyAsync(IReadOnlyList<string> connections, IEnumerable<string> extraDatabases)
        {
            var notes = new StringBuilder();
            DbSchema main = null;

            foreach (var conn in connections)
            {
                string label = Describe(conn);
                try
                {
                    var loaded = await LoadSqlServerAsync(conn, main == null ? extraDatabases : null).ConfigureAwait(false);
                    if (main == null) { main = loaded; if (loaded.Notes != null) notes.AppendLine(loaded.Notes); continue; }

                    if (loaded.Notes != null) notes.AppendLine(loaded.Notes);
                    var extras = loaded.Databases.ToList();
                    loaded.Databases = new List<DbSchema>();
                    foreach (var db in new[] { loaded }.Concat(extras))
                    {
                        if (!db.DatabaseKnown) { notes.AppendLine("Connection " + label + " has no Initial Catalog; skipped."); continue; }
                        if (main.ForDatabase(db.Database) != null) continue;      // already known (first one wins)
                        main.Databases.Add(db);
                    }
                }
                catch (Exception ex)
                {
                    notes.AppendLine("Could not read " + label + ": " + ex.Message);
                }
            }

            if (main == null) throw new InvalidOperationException(notes.Length == 0 ? "No connection string." : notes.ToString().TrimEnd());
            main.Notes = notes.Length == 0 ? null : notes.ToString().TrimEnd();
            main.BuildIndex();
            return main;
        }

        private static string Describe(string connection)
        {
            try { var b = new SqlConnectionStringBuilder(connection); return b.DataSource + "/" + b.InitialCatalog; }
            catch (Exception) { return "(invalid connection string)"; }
        }
        /// <summary>The same catalog queries, against the connection's current database or against [database].sys.*</summary>
        private static async Task<DbSchema> ReadCatalogAsync(SqlConnection conn, string database)
        {
            string Q(string sql) => database == null ? sql : sql.Replace("sys.", "[" + database.Replace("]", "]]") + "].sys.");

            var schema = new DbSchema();
            var tables = new Dictionary<string, DbTable>(StringComparer.OrdinalIgnoreCase);

            using (var cmd = new SqlCommand(Q(ColumnsQuery), conn) { CommandTimeout = 30 })
            using (var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false))
            {
                while (await r.ReadAsync().ConfigureAwait(false))
                {
                    string sch = r.GetString(0), name = r.GetString(1);
                    string key = sch + "." + name;
                    if (!tables.TryGetValue(key, out var table))
                    {
                        table = new DbTable { Schema = sch, Name = name, IsView = Convert.ToInt32(r.GetValue(2)) == 1 };
                        tables[key] = table;
                        schema.Tables.Add(table);
                    }
                    table.Columns.Add(new DbColumn
                    {
                        Name = r.GetString(3),
                        Type = FormatType(r.GetString(4), Convert.ToInt32(r.GetValue(5)), Convert.ToInt32(r.GetValue(6)), Convert.ToInt32(r.GetValue(7))),
                        Nullable = Convert.ToInt32(r.GetValue(8)) == 1,
                        Pk = Convert.ToInt32(r.GetValue(9)) == 1
                    });
                }
            }

            using (var cmd = new SqlCommand(Q(ForeignKeysQuery), conn) { CommandTimeout = 30 })
            using (var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false))
            {
                long currentFk = -1;
                DbForeignKey fk = null;
                while (await r.ReadAsync().ConfigureAwait(false))
                {
                    long id = Convert.ToInt64(r.GetValue(0));
                    string key = r.GetString(1) + "." + r.GetString(2);
                    if (!tables.TryGetValue(key, out var owner)) continue;

                    if (id != currentFk)
                    {
                        fk = new DbForeignKey { RefSchema = r.GetString(4), RefTable = r.GetString(5) };
                        owner.ForeignKeys.Add(fk);
                        currentFk = id;
                    }
                    fk.Columns.Add(r.GetString(3));
                    fk.RefColumns.Add(r.GetString(6));
                }
            }

            using (var cmd = new SqlCommand(Q(ProceduresQuery), conn) { CommandTimeout = 30 })
            using (var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false))
            {
                while (await r.ReadAsync().ConfigureAwait(false))
                    schema.Procedures.Add(new DbRoutine { Schema = r.GetString(0), Name = r.GetString(1) });
            }

            schema.BuildIndex();
            return schema;
        }

        internal static string FormatType(string type, int maxLength, int precision, int scale)
        {
            return type.ToLowerInvariant() switch
            {
                "char" or "varchar" or "binary" or "varbinary" => type + "(" + (maxLength == -1 ? "max" : maxLength.ToString()) + ")",
                "nchar" or "nvarchar" => type + "(" + (maxLength == -1 ? "max" : (maxLength / 2).ToString()) + ")",
                "decimal" or "numeric" => type + "(" + precision + "," + scale + ")",
                "datetime2" or "datetimeoffset" or "time" => scale == 7 ? type : type + "(" + scale + ")",
                _ => type,
            };
        }
    }
}
