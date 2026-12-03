using Microsoft.VisualStudio.Shell;
using SqlTools.Detection;
using SqlTools.Parsing;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SqlTools.Options
{
    /// <summary>
    /// Thread-safe access to the option page for the classifier, taggers and completion source. Until the package
    /// has loaded, defaults are returned and the package load is requested (the same trick the old extension used).
    /// </summary>
    internal static class SqlToolsOptions
    {
        private static SqlToolsOptionPageGrid _current;
        private static readonly SqlToolsOptionPageGrid Defaults = new SqlToolsOptionPageGrid();
        private static int _loadRequested;
        private static int _version;

        private static int _detectionVersion = -1;
        private static DetectionSettings _detection;
        private static int _completionVersion = -1;
        private static SqlCompletionSettings _completion;
        private static int _holeVersion = -1;
        private static HoleCheckSettings _holeChecks;
        private static int _aliasVersion = -1;
        private static IReadOnlyDictionary<string, string> _databaseAliases;

        /// <summary>Increases whenever options are applied; lets caches notice that settings changed.</summary>
        public static int Version => Volatile.Read(ref _version);

        public static SqlToolsOptionPageGrid Current
        {
            get
            {
                var c = Volatile.Read(ref _current);
                if (c != null) return c;
                RequestPackageLoad();
                return Defaults;
            }
        }

        internal static void Attach(SqlToolsOptionPageGrid page)
        {
            Volatile.Write(ref _current, page);
            page.ApplyIndexSettings();
            Interlocked.Increment(ref _version);
        }

        internal static void NotifyApplied() => Interlocked.Increment(ref _version);

        public static DetectionSettings GetDetection()
        {
            int v = Version;
            var cached = _detection;
            if (cached != null && _detectionVersion == v) return cached;

            var o = Current;
            var fresh = new DetectionSettings
            {
                Sensitivity = o.DetectionSensitivity == SqlDetectionSensitivity.Strict ? DetectionSensitivity.Strict
                            : o.DetectionSensitivity == SqlDetectionSensitivity.Loose ? DetectionSensitivity.Loose
                            : DetectionSensitivity.Smart,
                Names = new NameHeuristics(o.StrongNameHints, o.WeakNameHints)
            };
            _detection = fresh;
            _detectionVersion = v;
            return fresh;
        }
        /// <summary>The main connection string followed by the additional ones (duplicates removed).</summary>
        public static string[] GetConnectionStrings()
        {
            var list = new List<string>();
            if (!string.IsNullOrWhiteSpace(Current.ConnectionString)) list.Add(Current.ConnectionString.Trim());
            foreach (var raw in (Current.AdditionalConnectionStrings ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("//")) continue;
                list.Add(line);
            }
            return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public static SqlCompletionSettings GetCompletion()
        {
            int v = Version;
            var cached = _completion;
            if (cached != null && _completionVersion == v) return cached;

            var o = Current;
            var fresh = new SqlCompletionSettings
            {
                KeywordCase = o.KeywordCasing == SqlKeywordCasing.Lower ? KeywordCase.Lower
                            : o.KeywordCasing == SqlKeywordCasing.MatchTyped ? KeywordCase.MatchTyped
                            : KeywordCase.Upper,
                Qualify = o.QualifyColumns == SqlColumnQualifyMode.Never ? ColumnQualification.Never
                        : o.QualifyColumns == SqlColumnQualifyMode.WhenMultipleSources ? ColumnQualification.WhenMultipleSources
                        : ColumnQualification.WhenAmbiguous,
                IncludeDefaultSchema = o.IncludeDefaultSchema,
                AllowStatementStart = o.SuggestStatementStarters,
                SuggestTableAliases = o.SuggestTableAliases
            };
            _completion = fresh;
            _completionVersion = v;
            return fresh;
        }

        /// <summary>Settings for the checks on interpolated C# values (wrappers, types).</summary>
        public static HoleCheckSettings GetHoleChecks()
        {
            int v = Version;
            var cached = _holeChecks;
            if (cached != null && _holeVersion == v) return cached;

            var o = Current;
            var fresh = HoleCheckSettings.Parse(o.ValueWrappers, o.SafeExpressions);
            fresh.Enabled = o.EnableValueChecks;
            fresh.WarnUnwrapped = o.WarnUnwrappedValues;
            fresh.CheckTypes = o.CheckValueTypes;
            _holeChecks = fresh;
            _holeVersion = v;
            return fresh;
        }

        public static DiagnosticOptions GetDiagnosticOptions() =>
            new DiagnosticOptions { CheckUnqualifiedColumns = Current.CheckUnqualifiedColumns, CheckAmbiguousColumns = Current.CheckAmbiguousColumns };

        /// <summary>"Globals.archiveDb=Archive;..." as a lookup from the normalised C# expression to the database name.</summary>
        public static IReadOnlyDictionary<string, string> GetDatabaseAliases()
        {
            int v = Version;
            var cached = _databaseAliases;
            if (cached != null && _aliasVersion == v) return cached;

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string list = Current.DatabaseConstants ?? "";
            foreach (var entry in list.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = entry.IndexOf('=');
                if (eq <= 0) continue;
                string expression = SqlModel.NormalizeExpression(entry.Substring(0, eq));
                string database = entry.Substring(eq + 1).Trim();
                if (expression.Length > 0 && database.Length > 0) map[expression] = database;
            }
            _databaseAliases = map;
            _aliasVersion = v;
            return map;
        }

        /// <summary>The databases named in "Additional databases".</summary>
        public static string[] GetAdditionalDatabases() =>
            (Current.AdditionalDatabases ?? "")
                .Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        private static void RequestPackageLoad()
        {
            if (Interlocked.Exchange(ref _loadRequested, 1) != 0) return;
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await AsyncServiceProvider.GlobalProvider.GetServiceAsync(typeof(SqlToolsPackage));
                }
                catch (Exception)
                {
                    Volatile.Write(ref _loadRequested, 0);
                }
            });
        }
    }
}
