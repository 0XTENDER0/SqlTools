using System;
using System.Globalization;

namespace SqlTools.Options
{
    /// <summary>
    /// <para>
    /// Converts option values to and from the text that goes through the Unified Settings API. Every setting is read and written
    /// as a string (the way Roslyn's own persister does it), so nothing depends on how the settings store types a value.
    /// </para>
    /// <para>
    /// Booleans are "true"/"false", numbers are plain digits, enums use the camelCase member name ("matchTyped"). Parsing is
    /// forgiving on purpose: it also reads what the old options page stored in the registry ("True", "Smart", "24").
    /// Numbers are shown as text in the page (a string setting), so a bad entry simply fails to parse and the caller keeps the old value.
    /// </para>
    /// </summary>
    internal static class UnifiedSettingValues
    {
        public static string Format(object value)
        {
            return value switch
            {
                null => "",
                bool b => b ? "true" : "false",
                int i => i.ToString(CultureInfo.InvariantCulture),
                Enum e => UnifiedSettingIds.CamelCase(e.ToString()),
                string s => s,
                _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
            };
        }

        /// <summary>False when the text is not a valid value of <paramref name="type"/> (bool, int, string or an enum).</summary>
        public static bool TryParse(Type type, string text, out object value)
        {
            value = null;
            if (type == typeof(string)) { value = text ?? ""; return true; }
            if (text == null) return false;
            string t = text.Trim();

            if (type == typeof(bool))
            {
                if (!bool.TryParse(t, out bool b)) return false;
                value = b;
                return true;
            }
            if (type == typeof(int))
            {
                if (!int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i)) return false;
                value = i;
                return true;
            }
            if (type.IsEnum)
            {
                // Only a single named member is valid; numeric values and comma-separated flags are rejected.
                if (t.Length == 0 || char.IsDigit(t[0]) || t[0] == '-' || t.IndexOf(',') >= 0) return false;
                string name = Array.Find(Enum.GetNames(type), candidate =>
                    string.Equals(candidate, t, StringComparison.OrdinalIgnoreCase));
                if (name == null) return false;
                value = Enum.Parse(type, name);
                return true;
            }
            return false;
        }
    }
}
