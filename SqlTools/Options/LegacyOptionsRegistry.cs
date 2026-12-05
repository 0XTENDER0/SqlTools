using Microsoft.Win32;
using System;
using System.Collections.Generic;

namespace SqlTools.Options
{
    /// <summary>
    /// The registry side of <see cref="LegacyOptions"/>: reads what the old options page stored, in this Visual Studio instance or in the
    /// hives of older Visual Studio versions. Read-only (the marker that ends the one-time migration is written by the package).
    /// Never throws: a registry that cannot be read simply has nothing to import.
    /// </summary>
    internal static class LegacyOptionsRegistry
    {
        internal sealed class Found
        {
            public string Hive;                                         // "17.0_a1b2c3d4"
            public IReadOnlyDictionary<string, object> Values;
        }

        /// <summary>Every value of the key, by name.</summary>
        public static IReadOnlyDictionary<string, object> Read(RegistryKey key)
        {
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            try
            {
                foreach (string name in key.GetValueNames())
                    values[name] = key.GetValue(name);
            }
            catch (Exception) { }
            return values;
        }

        /// <summary>The old page's values in every older Visual Studio user hive that has them (HKCU\Software\Microsoft\VisualStudio\17.0_*).</summary>
        public static List<Found> FindInOlderVisualStudios()
        {
            var found = new List<Found>();
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\VisualStudio"))
                {
                    if (root == null) return found;
                    foreach (string name in root.GetSubKeyNames())
                    {
                        if (!LegacyOptions.IsOlderVisualStudioHive(name, out _)) continue;
                        try
                        {
                            using (var key = root.OpenSubKey(name + "\\" + LegacyOptions.RegistryPath))
                                if (key != null) found.Add(new Found { Hive = name, Values = Read(key) });
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
            return found;
        }
    }
}
