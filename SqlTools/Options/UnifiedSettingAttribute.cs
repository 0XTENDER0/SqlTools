using System;

namespace SqlTools.Options
{
    /// <summary>
    /// Extra information for the Visual Studio 2026 settings page about an option of <c>SqlToolsOptionPageGrid</c>.
    /// Everything else (group, title, description, default, choices of an enum) is taken from the property itself:
    /// [Category], [DisplayName], [Description], the initialiser and the enum type. See <see cref="UnifiedSettingIds"/>.
    /// The page-only parts of the old DialogPage attributes (editors, GUIDs) are gone with the old page.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    internal sealed class UnifiedSettingAttribute : Attribute
    {
        /// <summary>
        /// Name of a boolean option (use nameof). The option is greyed out in the page while that one is off. Only for options that
        /// really have no effect then, which the code decides: do not add it for a guess.
        /// </summary>
        public string EnabledWhen { get; set; }

        /// <summary>
        /// Title of a sub-group of the option's [Category], one of <see cref="UnifiedSettingIds.SubGroups"/>. The setting keeps its id
        /// (<c>sqlToolsPlusPlus.&lt;group&gt;.&lt;name&gt;</c>, never renamed) and is only <em>placed</em> in the sub-group on the page.
        /// </summary>
        public string SubGroup { get; set; }
    }
}
