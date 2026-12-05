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

        /// <summary>
        /// Display order of the five groups on the page (the "order" of a category). The first group comes first; the sub-groups
        /// of a group use the same scheme inside it. The key is a real one: shipping extensions use it on categories.
        /// </summary>
        public static int GroupOrder(string categoryName)
        {
            for (int i = 0; i < Groups.Count; i++)
                if (string.Equals(Groups[i].Key, categoryName, StringComparison.Ordinal)) return 100 + 10 * i;
            return -1;
        }

        /// <summary>
        /// Sub-groups of a group, in display order: the group's [Category] text, the title of the sub-group (what the options write
        /// in <c>[UnifiedSetting(SubGroup = ...)]</c>) and the id segment. An option is <em>placed</em> in its sub-group; its own id
        /// does not change, so stored values stay where they are.
        /// </summary>
        public static readonly IReadOnlyList<SubGroupInfo> SubGroups = new[]
        {
            new SubGroupInfo("Database schema", "Connection", "connection"),
            new SubGroupInfo("Database schema", "Checks and hover info", "checks"),
            new SubGroupInfo("Database schema", "Result classes", "resultClasses"),
        };

        internal sealed class SubGroupInfo
        {
            public SubGroupInfo(string group, string title, string idSegment) { Group = group; Title = title; IdSegment = idSegment; }
            public string Group { get; }
            public string Title { get; }
            public string IdSegment { get; }
            /// <summary>"sqlToolsPlusPlus.schema.connection".</summary>
            public string Id => GroupId(Group) + "." + IdSegment;
        }

        /// <summary>The sub-group with this title inside this group, or null.</summary>
        public static SubGroupInfo FindSubGroup(string categoryName, string title)
        {
            foreach (var s in SubGroups)
                if (string.Equals(s.Group, categoryName, StringComparison.Ordinal) && string.Equals(s.Title, title, StringComparison.Ordinal)) return s;
            return null;
        }

        /// <summary>
        /// Id of the page the old options dialog had (the GUID of the old DialogPage class). It is written as "legacyOptionPageId" on the
        /// root category, so a link to the old page opens the new one. Visual Studio only needs the GUID, the page itself is gone.
        /// </summary>
        public const string LegacyOptionPageId = "c93c1776-dd41-4659-9fb0-973bb98d3867";

        /// <summary>
        /// A Tools-menu command shown as a button in a category of the page: the command (set GUID and numeric id) must exist in
        /// SqlToolsPackage.vsct (a test checks it).
        /// </summary>
        internal sealed class CategoryCommand
        {
            public CategoryCommand(string categoryId, string text, string commandSet, int commandId) { CategoryId = categoryId; Text = text; CommandSet = commandSet; CommandId = commandId; }
            public string CategoryId { get; }
            public string Text { get; }
            public string CommandSet { get; }
            public int CommandId { get; }
        }

        /// <summary>The GUID of the command set of the package (same as SqlToolsPackage.CommandSetGuid and the vsct).</summary>
        public const string CommandSetGuid = "4b1c9ced-6ce8-4776-b55b-c2067285b486";

        /// <summary>Buttons on the page. Ids are SqlToolsPackage.CreateDbIniCommandId and RefreshSchemaCommandId.</summary>
        public static readonly IReadOnlyList<CategoryCommand> Commands = new[]
        {
            new CategoryCommand(Root + ".schema.connection", "Create db.ini...", CommandSetGuid, 0x0101),
            new CategoryCommand(Root + ".schema.connection", "Refresh schema", CommandSetGuid, 0x0100),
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
