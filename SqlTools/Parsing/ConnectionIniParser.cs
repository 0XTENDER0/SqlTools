using System;
using System.Collections.Generic;
using System.Text;

namespace SqlTools.Parsing
{
    /// <summary>One connection as written in a db.ini file. The password is still the raw (encrypted) line.</summary>
    internal sealed class IniConnection
    {
        public string Server;
        public string Database;
        /// <summary>Empty means Windows authentication.</summary>
        public string User = "";
        /// <summary>The line as written: "DPAPI:base64..." or empty.</summary>
        public string EncryptedPassword = "";
    }

    /// <summary>
    /// Reads the positional db.ini format, one value per line:
    ///   1. server            (e.g. MYSERVER\SQLEXPRESS)
    ///   2. initial catalog
    ///   3. user              (blank or missing = Windows authentication)
    ///   4. password          ("DPAPI:..." or blank or missing)
    /// Lines starting with # or ; are comments. Blank lines before the server are ignored.
    /// No file access and no decryption happens here, so it can be tested anywhere.
    /// </summary>
    internal static class ConnectionIniParser
    {
        public const string DpapiPrefix = "DPAPI:";

        public static IniConnection Parse(IEnumerable<string> lines, out string error)
        {
            error = null;
            var values = new List<string>();
            bool first = true;
            foreach (var raw in lines ?? new string[0])
            {
                string line = (raw ?? "").Trim().TrimStart('\uFEFF').Trim();
                if (line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith(";", StringComparison.Ordinal)) continue;
                if (first && line.Length == 0) continue;       // blank lines before the server
                first = false;
                values.Add(line);
            }

            if (values.Count == 0 || values[0].Length == 0) { error = "The first line (server) is empty."; return null; }
            if (values.Count < 2 || values[1].Length == 0) { error = "The second line (initial catalog) is missing or empty."; return null; }

            return new IniConnection
            {
                Server = values[0],
                Database = values[1],
                User = values.Count > 2 ? values[2] : "",
                EncryptedPassword = values.Count > 3 ? values[3] : ""
            };
        }

        /// <summary>
        /// Turns decrypted bytes back into text. Tools that encrypt on Windows use either UTF-8 or UTF-16 ("Unicode");
        /// ASCII text in UTF-16 has a zero byte after every character, which is how the two are told apart.
        /// </summary>
        public static string DecodePasswordBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return "";
            bool utf16 = bytes.Length % 2 == 0;
            if (utf16)
                for (int i = 1; i < bytes.Length; i += 2)
                    if (bytes[i] != 0) { utf16 = false; break; }
            string text = utf16 ? Encoding.Unicode.GetString(bytes) : Encoding.UTF8.GetString(bytes);
            return text.TrimEnd('\0');
        }
    }
}
