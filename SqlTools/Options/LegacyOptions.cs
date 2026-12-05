using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace SqlTools.Options
{
    /// <summary>
    /// Reads the values the OLD options page (a Visual Studio DialogPage) left in the registry, for two one-time jobs:
    /// the first start of this version in the same Visual Studio (the values are copied into the Visual Studio 2026 settings),
    /// and the command "Import settings of an older Visual Studio" (the values of a Visual Studio 2022 hive).
    /// No Visual Studio types in here, so the tests can use it; the registry itself is read in <c>LegacyOptionsRegistry</c>.
    ///
    /// The old page stored every property by its name under <c>&lt;hive&gt;\DialogPage\SqlTools.Options.SqlToolsOptionPageGrid</c>:
    /// bool as "True"/"False", numbers as digits, enums by member name, text as it is. <see cref="UnifiedSettingValues"/> reads all of those.
    /// </summary>
    internal static class LegacyOptions
    {
        /// <summary>The key of the old page below the registry root of a Visual Studio instance (namespace and class name of the grid class: never rename it).</summary>
        public const string RegistryPath = @"DialogPage\SqlTools.Options.SqlToolsOptionPageGrid";

        /// <summary>
        /// Value written into that key after the values were copied, so they are copied only once. Without it a value that was reset to its
        /// default in the new page would come back from the old registry key at the next start.
        /// </summary>
        public const string DoneMarker = "MigratedToUnifiedSettings";

        /// <summary>One option of the page: its property name, type and default value.</summary>
        internal sealed class Option
        {
            public Option(string name, Type type, object defaultValue) { Name = name; Type = type; Default = defaultValue; }
            public string Name { get; }
            public Type Type { get; }
            public object Default { get; }
        }

        /// <summary>
        /// The typed old value, when <paramref name="raw"/> holds one that parses and differs from the default. A value equal to its
        /// default counts as "not set" (the same rule as everywhere else), so it is not imported and cannot overwrite a changed value.
        /// </summary>
        public static bool TryImport(Option option, object raw, out object value)
        {
            value = null;
            if (raw == null) return false;
            string text = raw as string ?? Convert.ToString(raw, CultureInfo.InvariantCulture);
            if (!UnifiedSettingValues.TryParse(option.Type, text, out object parsed)) return false;
            if (Equals(parsed, option.Default)) return false;
            value = parsed;
            return true;
        }

        /// <summary>All values of <paramref name="raw"/> (registry value name to value) that can be imported: property name to typed value.</summary>
        public static Dictionary<string, object> Importable(IEnumerable<Option> options, IReadOnlyDictionary<string, object> raw)
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            if (raw == null) return result;
            foreach (var option in options)
                if (raw.TryGetValue(option.Name, out object r) && TryImport(option, r, out object value))
                    result[option.Name] = value;
            return result;
        }

        private static readonly Regex OlderHive = new Regex(@"^(?<major>\d+)\.0(_[0-9a-fA-F]{8})?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// True for the name of a user registry hive of an installed Visual Studio older than 18 ("17.0_a1b2c3d4", "16.0"). The private
        /// configuration hive ("..._Config") and experimental instances ("17.0Exp") are not matched; neither holds the user's options.
        /// </summary>
        public static bool IsOlderVisualStudioHive(string name, out int major)
        {
            major = 0;
            if (string.IsNullOrEmpty(name)) return false;
            var m = OlderHive.Match(name);
            return m.Success && int.TryParse(m.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out major) && major < 18;
        }
    }
}
