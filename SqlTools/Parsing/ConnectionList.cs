using System;
using System.Collections.Generic;

namespace SqlTools.Parsing
{
    /// <summary>
    /// Splits the "Additional connection strings" option into single connection strings.
    /// Entries are separated by a line break or by "||". The double bar exists because the setting in the Visual Studio 2026
    /// settings page is a single-line text box; a connection string never contains "||" itself.
    /// Empty entries and lines starting with # or // are ignored. No Visual Studio types: tested without Visual Studio.
    /// </summary>
    internal static class ConnectionList
    {
        public static string[] Split(string text)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return result.ToArray();

            foreach (var rawLine in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                // a comment is a whole line; judge it before splitting, so "# old || backup" is not half a connection string
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("//")) continue;

                foreach (var part in line.Split(new[] { "||" }, StringSplitOptions.None))
                {
                    string entry = part.Trim();
                    if (entry.Length > 0) result.Add(entry);
                }
            }
            return result.ToArray();
        }
    }
}
