using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SqlTools.Schema
{
    internal sealed class DbColumn
    {
        public string Name { get; set; }
        /// <summary>Display type, e.g. "nvarchar(50)", "decimal(18,2)", "int".</summary>
        public string Type { get; set; }
        public bool Nullable { get; set; }
        public bool Pk { get; set; }
    }

    internal sealed class DbForeignKey
    {
        public List<string> Columns { get; set; } = new List<string>();
        public string RefSchema { get; set; }
        public string RefTable { get; set; }
        public List<string> RefColumns { get; set; } = new List<string>();
    }

    internal sealed class DbTable
    {
        public string Schema { get; set; }
        public string Name { get; set; }
        public bool IsView { get; set; }
        public List<DbColumn> Columns { get; set; } = new List<DbColumn>();
        public List<DbForeignKey> ForeignKeys { get; set; } = new List<DbForeignKey>();

        /// <summary>True for tables the query itself defines: a derived table "(SELECT ...) x" or a CTE.</summary>
        [JsonIgnore] public bool Synthetic { get; set; }
        /// <summary>"derived table" or "CTE" (for hover text).</summary>
        [JsonIgnore] public string SyntheticKind { get; set; }
        /// <summary>The column list is known to be incomplete (e.g. SELECT * over something we can't resolve). Never use it to flag typos.</summary>
        [JsonIgnore] public bool Partial { get; set; }

        [JsonIgnore] public string FullName => string.IsNullOrEmpty(Schema) ? Name : Schema + "." + Name;

        public DbColumn FindColumn(string name) =>
            Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    internal sealed class DbRoutine
    {
        public string Schema { get; set; }
        public string Name { get; set; }
        [JsonIgnore] public string FullName => string.IsNullOrEmpty(Schema) ? Name : Schema + "." + Name;
    }

    internal sealed class DbSchema
    {
        private static readonly string[] DefaultSchemas = { "dbo", "public", "main" };

        public List<DbTable> Tables { get; set; } = new List<DbTable>();
        public List<DbRoutine> Procedures { get; set; } = new List<DbRoutine>();

        /// <summary>Database the schema was read from (optional "database" in sqltools.schema.json).</summary>
        public string Database { get; set; }

        /// <summary>
        /// Other databases that queries reference by name (Archive.dbo.Orders). Each entry is a complete schema of
        /// its own with its "database" set; in JSON: "databases": [ { "database": "Archive", "tables": [...] } ].
        /// </summary>
        public List<DbSchema> Databases { get; set; } = new List<DbSchema>();

        /// <summary>The schema of the named database: this one, one of <see cref="Databases"/>, or null if unknown.</summary>
        public DbSchema ForDatabase(string name)
        {
            if (string.IsNullOrEmpty(name)) return this;
            if (MatchesDatabase(name)) return this;
            if (Databases != null)
                foreach (var d in Databases)
                    if (d != null && d.MatchesDatabase(name)) return d;
            return null;
        }

        [JsonIgnore] public bool HasOtherDatabases => Databases != null && Databases.Count > 0;

        [JsonIgnore] public bool DatabaseKnown => !string.IsNullOrEmpty(Database);
        public bool MatchesDatabase(string name) => DatabaseKnown && string.Equals(Database, name, StringComparison.OrdinalIgnoreCase);

        [JsonIgnore] public IEnumerable<string> SchemaNames { get { EnsureIndex(); return _schemaNames; } }

        [JsonIgnore] public string Origin { get; set; }
        /// <summary>Things that went wrong while loading part of it (an extra database that could not be read).</summary>
        [JsonIgnore] public string Notes { get; set; }
        [JsonIgnore] public DateTime LoadedUtc { get; set; } = DateTime.UtcNow;

        private Dictionary<string, List<DbTable>> _byName;
        private HashSet<string> _schemaNames;

        public void BuildIndex()
        {
            _byName = new Dictionary<string, List<DbTable>>(StringComparer.OrdinalIgnoreCase);
            _schemaNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in Tables)
            {
                if (!_byName.TryGetValue(t.Name, out var list)) _byName[t.Name] = list = new List<DbTable>();
                list.Add(t);
                if (!string.IsNullOrEmpty(t.Schema)) _schemaNames.Add(t.Schema);
            }
        }

        public bool IsDefaultSchema(string schema) =>
            string.IsNullOrEmpty(schema) || DefaultSchemas.Contains(schema, StringComparer.OrdinalIgnoreCase);

        public bool IsSchemaName(string name) { EnsureIndex(); return _schemaNames.Contains(name); }

        public IEnumerable<DbTable> TablesInSchema(string schema) =>
            Tables.Where(t => string.Equals(t.Schema, schema, StringComparison.OrdinalIgnoreCase));

        /// <summary>Resolves "Users" or "dbo.Users". Prefers a default schema when the bare name is ambiguous.</summary>
        public DbTable FindTable(string schema, string name)
        {
            EnsureIndex();
            if (string.IsNullOrEmpty(name) || !_byName.TryGetValue(name, out var list)) return null;
            if (!string.IsNullOrEmpty(schema))
                return list.FirstOrDefault(t => string.Equals(t.Schema, schema, StringComparison.OrdinalIgnoreCase));
            return list.FirstOrDefault(t => IsDefaultSchema(t.Schema)) ?? list[0];
        }

        public DbTable FindTable(string[] nameParts)
        {
            if (nameParts == null || nameParts.Length == 0 || nameParts.Length > 2) return null;
            return nameParts.Length == 1 ? FindTable(null, nameParts[0]) : FindTable(nameParts[0], nameParts[1]);
        }

        private void EnsureIndex() { if (_byName == null) BuildIndex(); }

        // ---- JSON ----

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

        public static DbSchema FromJson(string json, string origin)
        {
            var schema = JsonSerializer.Deserialize<DbSchema>(json, JsonOptions) ?? new DbSchema();
            Normalize(schema, origin);
            return schema;
        }

        private static void Normalize(DbSchema schema, string origin)
        {
            schema.Tables = schema.Tables ?? new List<DbTable>();
            schema.Procedures = schema.Procedures ?? new List<DbRoutine>();
            schema.Databases = schema.Databases ?? new List<DbSchema>();
            foreach (var t in schema.Tables)
            {
                t.Columns = t.Columns ?? new List<DbColumn>();
                t.ForeignKeys = t.ForeignKeys ?? new List<DbForeignKey>();
            }
            schema.Origin = origin;
            schema.BuildIndex();
            foreach (var d in schema.Databases.Where(x => x != null).ToList())
            {
                d.Databases = new List<DbSchema>();      // one level only
                Normalize(d, origin);
            }
            schema.Databases = schema.Databases.Where(x => x != null).ToList();
        }
        /// <summary>The table if exactly one of the other databases has it, else null (none, or ambiguous).</summary>
        public DbTable FindTableInOtherDatabases(string[] parts)
        {
            if (Databases == null) return null;
            DbTable found = null;
            foreach (var d in Databases)
            {
                var t = d?.FindTable(parts);
                if (t == null) continue;
                if (found != null) return null;
                found = t;
            }
            return found;
        }
    }

    internal enum ValueKind { Unknown, Text, Number, Date, Identifier, List }

    internal static class SqlTypes
    {
        /// <summary>Which family a SQL Server type belongs to; used to compare a column with the C# wrapper feeding it.</summary>
        public static ValueKind KindOf(string type)
        {
            if (string.IsNullOrEmpty(type)) return ValueKind.Unknown;
            int paren = type.IndexOf('(');
            string t = (paren >= 0 ? type.Substring(0, paren) : type).Trim().ToLowerInvariant();
            return t switch
            {
                "int" or "bigint" or "smallint" or "tinyint" or "bit" or "decimal" or "numeric" or "money" or "smallmoney" or "float" or "real" => ValueKind.Number,
                "char" or "varchar" or "nchar" or "nvarchar" or "text" or "ntext" => ValueKind.Text,
                "date" or "datetime" or "datetime2" or "smalldatetime" or "datetimeoffset" or "time" => ValueKind.Date,
                _ => ValueKind.Unknown,
            };
        }
    }

    /// <summary>Tiny typo helper used for "did you mean" messages.</summary>
    internal static class Fuzzy
    {
        public static string Closest(string input, IEnumerable<string> candidates)
        {
            if (string.IsNullOrEmpty(input)) return null;
            int max = input.Length <= 4 ? 1 : input.Length <= 8 ? 2 : 3;
            string best = null;
            int bestDistance = int.MaxValue;
            foreach (var c in candidates)
            {
                if (string.Equals(c, input, StringComparison.OrdinalIgnoreCase)) return null;
                if (Math.Abs(c.Length - input.Length) > max) continue;
                int d = Distance(input.ToLowerInvariant(), c.ToLowerInvariant());
                if (d < bestDistance && d <= max) { best = c; bestDistance = d; }
            }
            return best;
        }

        // Damerau-Levenshtein (adjacent transposition counts as one edit: "Usres" -> "Users" is 1).
        internal static int Distance(string a, string b)
        {
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                        d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            return d[a.Length, b.Length];
        }
    }
}
