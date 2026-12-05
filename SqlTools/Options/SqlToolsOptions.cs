using Microsoft.VisualStudio.Shell;
using SqlTools.Detection;
using SqlTools.Parsing;
using SqlTools.Schema;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SqlTools.Options
{
    /// <summary>
    /// Thread-safe access to the options for the classifier, taggers and completion source. Until the package
    /// has loaded, defaults are returned and the package load is requested (the same trick the old extension used).
    /// </summary>
    internal static class SqlToolsOptions
    {
        private static SqlToolsOptionPageGrid _current;
        private static readonly SqlToolsOptionPageGrid Defaults = new SqlToolsOptionPageGrid();
        private static UnifiedSettingsBridge _bridge;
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

        /// <param name="bridge">Connection to the Visual Studio 2026 settings page; null when that service is not available.</param>
        internal static void Attach(SqlToolsOptionPageGrid page, UnifiedSettingsBridge bridge = null)
        {
            Volatile.Write(ref _bridge, bridge);
            Volatile.Write(ref _current, page);
            page.ApplyIndexSettings();
            Interlocked.Increment(ref _version);
        }

        internal static void NotifyApplied() => Interlocked.Increment(ref _version);

        /// <summary>
        /// Copies option values to the Visual Studio 2026 settings store (all of them, or only the named properties). Called after a
        /// command changed an option, so the page shows it and it survives a restart. Does nothing without the bridge.
        /// </summary>
        internal static void PushToUnifiedSettings(params string[] propertyNames) =>
            Volatile.Read(ref _bridge)?.Push(propertyNames);

        /// <summary>
        /// Copies the values of an older Visual Studio's options page (see <see cref="LegacyOptions"/>) into the settings. Returns how many
        /// options changed, or -1 when the settings service is not available. UI thread.
        /// </summary>
        internal static int ImportFromOlderVisualStudio(IReadOnlyDictionary<string, object> registryValues) =>
            Volatile.Read(ref _bridge)?.Import(registryValues) ?? -1;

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
        /// <summary>
        /// The main connection string followed by the additional ones (duplicates removed). When a connection folder is set,
        /// its db.ini (and db.*.ini) come first and replace the "Connection string" option; if the folder holds nothing usable
        /// the option is used as before. While the folder is still being read nothing is returned, so no schema load starts
        /// against the wrong database. <paramref name="fresh"/> reads the disk now (only call it off the UI thread).
        /// </summary>
        public static string[] GetConnectionStrings(bool fresh = false)
        {
            var list = new List<string>();
            var o = Current;
            string folder = o.ConnectionIniFolder;

            string[] fromIni = null;
            if (!string.IsNullOrWhiteSpace(folder))
            {
                fromIni = fresh ? ConnectionIniReader.ReadFresh(folder) : ConnectionIniReader.Read(folder);
                if (fromIni == null) return new string[0];          // first read still running; Changed will trigger a reload
            }

            if (fromIni != null && fromIni.Length > 0) list.AddRange(fromIni);
            else if (!string.IsNullOrWhiteSpace(o.ConnectionString)) list.Add(o.ConnectionString.Trim());
            list.AddRange(ConnectionList.Split(Current.AdditionalConnectionStrings));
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
