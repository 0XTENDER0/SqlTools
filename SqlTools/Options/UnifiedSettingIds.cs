using System;
using System.Collections.Generic;

namespace SqlTools.Options
{
    /// <summary>
    /// Names used by the Unified Settings page (Visual Studio 2026). No Visual Studio types in here, so the tests can use it:
    /// the registration file is generated from <c>SqlToolsOptionPageGrid</c> with exactly these rules, and the settings bridge
    /// at run time uses the same rules to find the setting of a property.
    ///
    /// A setting id is <c>sqlToolsPlusPlus.&lt;group&gt;.&lt;propertyName in camelCase&gt;</c>, for example
    /// <c>sqlToolsPlusPlus.detection.enableColoring</c>. The group comes from the [Category] of the property. Ids are stored in the
    /// user's roaming profile: never change one after a release (renaming a C# property changes its id, and the tests will show
    /// the difference in the generated file).
    /// </summary>
    internal static class UnifiedSettingIds
    {
        public const string Root = "sqlToolsPlusPlus";
        public const string RootTitle = "Sql Tools ++";

        /// <summary>The groups of the page in display order: the [Category] text of the options and the id segment of the group.</summary>
        public static readonly IReadOnlyList<KeyValuePair<string, string>> Groups = new[]
        {
            new KeyValuePair<string, string>("Detection", "detection"),
            new KeyValuePair<string, string>("IntelliSense", "intellisense"),
            new KeyValuePair<string, string>("Database schema", "schema"),
            new KeyValuePair<string, string>("Syntax", "syntax"),
            new KeyValuePair<string, string>("Interpolated values", "values"),
        };

        /// <summary>The id of a group ("sqlToolsPlusPlus.detection"), or null when the [Category] text is not one of <see cref="Groups"/>.</summary>
        public static string GroupId(string categoryName)
        {
            foreach (var g in Groups)
                if (string.Equals(g.Key, categoryName, StringComparison.Ordinal)) return Root + "." + g.Value;
            return null;
        }

        /// <summary>The id of a setting, or null when the category is unknown.</summary>
        public static string Moniker(string categoryName, string propertyName)
        {
            string group = GroupId(categoryName);
            return group == null || string.IsNullOrEmpty(propertyName) ? null : group + "." + CamelCase(propertyName);
        }

        /// <summary>"EnableColoring" -> "enableColoring". Only the first letter changes (no property name starts with an acronym).</summary>
        public static string CamelCase(string name)
        {
            if (string.IsNullOrEmpty(name) || char.IsLower(name[0])) return name;
            return char.ToLowerInvariant(name[0]) + name.Substring(1);
        }
    }
}
