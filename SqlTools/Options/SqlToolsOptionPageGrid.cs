using SqlTools.Detection;
using SqlTools.Parsing;
using SqlTools.Schema;
using System;
using System.ComponentModel;
using System.Linq;
using System.Reflection;

namespace SqlTools.Options
{
    public enum SqlDetectionSensitivity
    {
        /// <summary>Only strings with a hint: a "sql" variable name, a SQL API, a language comment or attribute.</summary>
        [Description("Strict: only strings with a hint")]
        Strict,
        /// <summary>Hints, plus strings that are clearly complete SQL statements.</summary>
        [Description("Smart: hints and clearly complete statements (default)")]
        Smart,
        /// <summary>Also any string containing two or more SQL clause words (closest to the old behaviour).</summary>
        [Description("Loose: also any string with two or more SQL clause words")]
        Loose
    }

    public enum SqlKeywordCasing
    {
        [Description("UPPER CASE")]
        Upper,
        [Description("lower case")]
        Lower,
        [Description("Same case as typed")]
        MatchTyped
    }

    public enum SqlColumnQualifyMode
    {
        /// <summary>Never add an alias in front of a column.</summary>
        [Description("Never")]
        Never,
        /// <summary>Only when the same column name exists in more than one table of the query.</summary>
        [Description("Only when the column name is ambiguous (default)")]
        WhenAmbiguous,
        /// <summary>Whenever the query has more than one table.</summary>
        [Description("Whenever the query has more than one table")]
        WhenMultipleSources
    }

    /// <summary>
    /// All options of the extension, one property per option. This is a plain object: the settings of Visual Studio 2026
    /// (Unified Settings, see UnifiedSettings/sqlToolsPlusPlus.registration.json) are the only place users change them, and
    /// <see cref="UnifiedSettingsBridge"/> copies the stored values into the properties. The registration file is generated from
    /// this class (tests/SqlTools.Tests, <c>dotnet run -- --write-manifest</c>), so every option needs [Category], [DisplayName],
    /// [Description] and an initialiser. The class name and namespace stay as they were: the old options page stored its values
    /// under that name in the registry, which the one-time migration reads (<see cref="LegacyOptions"/>).
    /// </summary>
    public class SqlToolsOptionPageGrid
    {
        // ---------------------------------------------------------------- Detection / colouring

        [Category("Detection")]
        [DisplayName("Colorize SQL in strings")]
        [Description("Turns SQL syntax colouring on or off.")]
        public bool EnableColoring { get; set; } = true;

        [Category("Detection")]
        [DisplayName("Detection sensitivity")]
        [Description("Smart (default): strings are treated as SQL when they have a hint (a 'sql' variable name, SqlCommand, FromSqlRaw, '// language=sql', [StringSyntax(\"sql\")]) or are clearly a complete SQL statement. Strict: hints only. Loose: also any string with two or more SQL clause words.")]
        public SqlDetectionSensitivity DetectionSensitivity { get; set; } = SqlDetectionSensitivity.Smart;

        [Category("Detection")]
        [DisplayName("Names that always mean SQL")]
        [Description("Variable, property, parameter or method names containing any of these words (separated by ; or ,) are treated as SQL. Names such as sqlConnectionString or sqlServerName are excluded automatically.")]
        public string StrongNameHints { get; set; } = "sql;commandtext;cmdtext;tsql";

        [Category("Detection")]
        [DisplayName("Names that might mean SQL")]
        [Description("Names containing these words are only treated as SQL when the text already looks like SQL (e.g. 'query' or 'command'). This avoids popping up SQL suggestions for search queries and other ordinary text.")]
        public string WeakNameHints { get; set; } = "query;statement;stmt;command;cmd;select;insert;update;delete";

        // ---------------------------------------------------------------- IntelliSense

        // Name kept from the original extension so an existing saved setting carries over.
        [Category("IntelliSense")]
        [DisplayName("Enable auto-complete suggestions")]
        [Description("Provides SQL suggestions inside strings that are detected as SQL. Ctrl+Space inside any string forces them.")]
        public bool EnableAutoCompleteSuggestions { get; set; } = true;

        [UnifiedSetting(EnabledWhen = nameof(EnableAutoCompleteSuggestions))]
        [Category("IntelliSense")]
        [DisplayName("Keyword casing")]
        [Description("How keywords are inserted: UPPER, lower, or in the case you started typing.")]
        public SqlKeywordCasing KeywordCasing { get; set; } = SqlKeywordCasing.Upper;

        [UnifiedSetting(EnabledWhen = nameof(EnableAutoCompleteSuggestions))]
        [Category("IntelliSense")]
        [DisplayName("Qualify columns with the table alias")]
        [Description("When a column is suggested from a query with several tables, insert 'alias.Column'.")]
        public SqlColumnQualifyMode QualifyColumns { get; set; } = SqlColumnQualifyMode.WhenAmbiguous;

        [UnifiedSetting(EnabledWhen = nameof(EnableAutoCompleteSuggestions))]
        [Category("IntelliSense")]
        [DisplayName("Include the default schema in table names")]
        [Description("Insert 'dbo.Users' instead of 'Users' (tables in other schemas are always schema-qualified).")]
        public bool IncludeDefaultSchema { get; set; } = false;

        [UnifiedSetting(EnabledWhen = nameof(EnableAutoCompleteSuggestions))]
        [Category("IntelliSense")]
        [DisplayName("Suggest statement starters")]
        [Description("Offer SELECT / INSERT / UPDATE snippets at the start of an empty SQL string.")]
        public bool SuggestStatementStarters { get; set; } = true;

        [UnifiedSetting(EnabledWhen = nameof(EnableAutoCompleteSuggestions))]
        [Category("IntelliSense")]
        [DisplayName("Suggest table aliases")]
        [Description("After FROM / JOIN also offer 'table alias' (for example 'angebot_verpackung_sprache avs'), with an alias built from the initials of the name and unique within the query.")]
        public bool SuggestTableAliases { get; set; } = true;

        // ---------------------------------------------------------------- Schema

        [UnifiedSetting(SubGroup = "Connection")]
        [Category("Database schema")]
        [DisplayName("Connection folder (db.ini)")]
        [Description("Folder that contains a db.ini file (one value per line: server, initial catalog, user, encrypted password) and optionally db.<name>.ini files for additional databases. The password is encrypted with Windows DPAPI; create the file with Tools > Create SQL Tools db.ini.... When set, it replaces 'Connection string'. Leave empty to use 'Connection string'.")]
        public string ConnectionIniFolder { get; set; } = "";

        [UnifiedSetting(SubGroup = "Connection")]
        [Category("Database schema")]
        [DisplayName("Connection string (SQL Server)")]
        [Description("Used to read table and column names for suggestions. Only metadata is read, nothing is changed. Prefer a db.ini in 'Connection folder' (encrypted password) or Integrated Security: this value is stored unencrypted in your Visual Studio settings. A sqltools.schema.json file next to your code overrides this.")]
        public string ConnectionString { get; set; } = "";
        [UnifiedSetting(SubGroup = "Connection")]
        [Category("Database schema")]
        [DisplayName("Additional connection strings")]
        [Description("More SQL Server connection strings, one per line (lines starting with # are ignored). Each database is identified by its Initial Catalog, so Archive.dbo.Orders or a configured database constant picks the right one automatically. The first connection string overall is the main database; 'Additional databases' are read over that one. In the Visual Studio 2026 settings page this is a single line: separate the entries with ||")]
        public string AdditionalConnectionStrings { get; set; } = "";

        [UnifiedSetting(SubGroup = "Connection")]
        [Category("Database schema")]
        [DisplayName("Additional databases")]
        [Description("Other databases on the same server that your queries reference by name (Archive.dbo.Orders), separated by ; or ,. Their tables are read with the same connection. In a sqltools.schema.json use a \"databases\" list instead.")]
        public string AdditionalDatabases { get; set; } = "";

        [UnifiedSetting(SubGroup = "Connection")]
        [Category("Database schema")]
        [DisplayName("Database constants")]
        [Description("C# expressions that stand for a specific database, as expression=Database pairs separated by ;  For example 'Globals.archiveDb=Archive'. In {Globals.archiveDb}.dbo.Orders the tables of that database are used. Any other {expression} before a schema name is taken to be the main database.")]
        public string DatabaseConstants { get; set; } = "";

        [UnifiedSetting(SubGroup = "Connection")]
        [Category("Database schema")]
        [DisplayName("Auto-refresh (hours)")]
        [Description("How old the cached schema may get before it is re-read in the background, in whole hours. 0 = only when you run Tools > Refresh SQL Tools schema.")]
        public int AutoRefreshHours { get; set; } = 24;

        [UnifiedSetting(SubGroup = "Checks and hover info")]
        [Category("Database schema")]
        [DisplayName("Underline unknown tables and columns")]
        [Description("Shows a warning squiggle (with a 'did you mean' hint and a quick fix) for table names and alias.column references that don't exist in the schema.")]
        public bool EnableDiagnostics { get; set; } = true;

        [UnifiedSetting(SubGroup = "Checks and hover info", EnabledWhen = nameof(EnableDiagnostics))]
        [Category("Database schema")]
        [DisplayName("Underline unknown bare column names")]
        [Description("Also checks column names written without an alias (SELECT fk_bank_lfd_nr FROM ...). Only done when every table in the query is known; select-list aliases, CTEs, derived tables, hints and DDL are taken into account. Turn this off if you see false positives.")]
        public bool CheckUnqualifiedColumns { get; set; } = true;
        [UnifiedSetting(SubGroup = "Checks and hover info", EnabledWhen = nameof(EnableDiagnostics))]
        [Category("Database schema")]
        [DisplayName("Underline ambiguous column names")]
        [Description("Warns when a column written without an alias exists in more than one table of the same query.")]
        public bool CheckAmbiguousColumns { get; set; } = true;

        [UnifiedSetting(SubGroup = "Result classes", EnabledWhen = nameof(EnableDiagnostics))]
        [Category("Database schema")]
        [DisplayName("Compare selected columns with the result class")]
        [Description("For GetRecordAsync<dc_clFoo>(sql) and similar calls, warns about selected columns that dc_clFoo has no property for. The class is looked up in the .cs files of the solution folder.")]
        public bool CheckResultClasses { get; set; } = true;

        [UnifiedSetting(SubGroup = "Checks and hover info")]
        [Category("Database schema")]
        [DisplayName("Hover info for tables and columns")]
        [Description("Shows type, nullability and keys when hovering a known table or column.")]
        public bool EnableQuickInfo { get; set; } = true;
        [UnifiedSetting(SubGroup = "Result classes")]
        [Category("Database schema")]
        [DisplayName("Column attribute names")]
        [Description("Attributes whose first argument is the column name of a result-class property, separated by ; or ,. Default: DbColumn")]
        public string ColumnAttributeNames { get; set; } = "DbColumn";

        [UnifiedSetting(SubGroup = "Result classes")]
        [Category("Database schema")]
        [DisplayName("Skip-mapping attribute names")]
        [Description("Attributes that exclude a property from the column mapping, separated by ; or ,. Default: SkipMapping")]
        public string SkipAttributeNames { get; set; } = "SkipMapping";
        [UnifiedSetting(SubGroup = "Result classes")]
        [Category("Database schema")]
        [DisplayName("Generated classes: [DbColumn] attributes")]
        [Description("'Copy C# class for this query' writes [DbColumn(\"column\")] on PascalCase properties instead of properties named like the column.")]
        public bool GenerateDbColumnAttributes { get; set; } = true;

        [UnifiedSetting(SubGroup = "Result classes")]
        [Category("Database schema")]
        [DisplayName("Generated classes: base type")]
        [Description("Written after the class name, e.g. IDbMappable (a PostProcess() stub is added for IDbMappable). Leave empty for none.")]
        public string GeneratedClassBase { get; set; } = "IDbMappable";
        // ---------------------------------------------------------------- Syntax
        [Category("Syntax")]
        [DisplayName("Check T-SQL syntax")]
        [Description("Underlines T-SQL syntax errors (missing comma, unbalanced parentheses...) in red, using Microsoft's T-SQL parser. {holes} are treated as a name or a value; an error right at a {hole} is never shown. Strings that look like another dialect (LIMIT, ILIKE, backticks, :name parameters) are skipped.")]
        public bool EnableSyntaxChecks { get; set; } = true;
        [Category("Syntax")]
        [DisplayName("Format: uppercase function names")]
        [Description("'Format SQL' also writes COUNT(, ISNULL(, DATEADD( ... in capitals. Table, column and alias names keep their case.")]
        public bool FormatUppercaseFunctions { get; set; } = true;

        [Category("Syntax")]
        [DisplayName("Format: add semicolons")]
        [Description("'Format SQL' puts a ; after every statement. Off by default: a ';' before ELSE breaks IF ... ELSE.")]
        public bool FormatIncludeSemicolons { get; set; } = false;

        internal void ApplyIndexSettings()
        {
            ResultClassIndex.ColumnAttributes = SplitNames(ColumnAttributeNames, "DbColumn");
            ResultClassIndex.SkipAttributes = SplitNames(SkipAttributeNames, "SkipMapping");
        }

        private static string[] SplitNames(string list, string fallback)
        {
            var r = (list ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
                                .Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            return r.Length == 0 ? new[] { fallback } : r;
        }

        // ---------------------------------------------------------------- Interpolated values

        [Category("Interpolated values")]
        [DisplayName("Check interpolated values")]
        [Description("Checks C# values put into SQL with $\"...{value}...\" or + value: values that are not wrapped, wrappers that would quote twice, and wrappers that don't fit the column. Table, schema and database names are never judged.")]
        public bool EnableValueChecks { get; set; } = true;

        [UnifiedSetting(EnabledWhen = nameof(EnableValueChecks))]
        [Category("Interpolated values")]
        [DisplayName("Value wrappers")]
        [Description("Methods that turn a value into a safe SQL literal, as name=kind pairs separated by ;  kind is text, number or date (or empty for no type check). Matching uses the last part of the name. Default: mn.sql_str=text;mn.sql_num=number")]
        public string ValueWrappers { get; set; } = HoleCheckSettings.DefaultWrappers;

        [UnifiedSetting(EnabledWhen = nameof(EnableValueChecks))]
        [Category("Interpolated values")]
        [DisplayName("Safe expressions")]
        [Description("Expressions that may be put into SQL as they are (constants, not user input), separated by ;  A trailing * matches a prefix, e.g. Globals.*")]
        public string SafeExpressions { get; set; } = HoleCheckSettings.DefaultSafeExpressions;

        [UnifiedSetting(EnabledWhen = nameof(EnableValueChecks))]
        [Category("Interpolated values")]
        [DisplayName("Warn about unwrapped values")]
        [Description("Warn when a value in a value position (after =, <, >, LIKE, inside IN (...) or VALUES (...)) is not wrapped.")]
        public bool WarnUnwrappedValues { get; set; } = true;

        [UnifiedSetting(EnabledWhen = nameof(EnableValueChecks))]
        [Category("Interpolated values")]
        [DisplayName("Check wrapper against column type")]
        [Description("Warn when a text wrapper feeds a number column or the other way round (needs a schema).")]
        public bool CheckValueTypes { get; set; } = true;

        /// <summary>Name, type and default of every option (the properties that have a [Category]); used to read the values of the old options page.</summary>
        internal static System.Collections.Generic.List<LegacyOptions.Option> DescribeOptions()
        {
            var defaults = new SqlToolsOptionPageGrid();
            return typeof(SqlToolsOptionPageGrid).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(p => p.GetCustomAttribute<CategoryAttribute>() != null && p.CanRead && p.CanWrite)
                .Select(p => new LegacyOptions.Option(p.Name, p.PropertyType, p.GetValue(defaults)))
                .ToList();
        }

        /// <summary>What happens after the settings changed (the settings store changed, or a command changed an option).</summary>
        internal void ApplyChanges()
        {
            ApplyIndexSettings();
            SqlToolsOptions.NotifyApplied();
            ConnectionIniReader.Invalidate();
            SqlSchemaService.Instance.OnOptionsChanged();
            ResultClassIndex.Instance.Invalidate();
        }
    }
}
