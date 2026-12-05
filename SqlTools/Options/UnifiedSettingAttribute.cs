using System;

namespace SqlTools.Options
{
    /// <summary>
    /// Extra information for the Visual Studio 2026 settings page about an option of <c>SqlToolsOptionPageGrid</c>.
    /// Everything else (group, title, description, default, choices of an enum) is taken from the property itself:
    /// [Category], [DisplayName], [Description], the initialiser and the enum type. See <see cref="UnifiedSettingIds"/>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    internal sealed class UnifiedSettingAttribute : Attribute
    {
        /// <summary>
        /// Name of a boolean option (use nameof). The option is greyed out in the page while that one is off. Only for options that
        /// really have no effect then, which the code decides: do not add it for a guess.
        /// </summary>
        public string EnabledWhen { get; set; }
    }
}
