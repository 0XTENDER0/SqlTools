using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace SqlTools.Parsing
{
    /// <summary>
    /// Identity of "which database(s) did this schema come from", used as the in-memory key and the name of the disk cache
    /// file. Connection strings can contain a password, so only a SHA-256 hash of them is ever kept as a key.
    /// </summary>
    internal static class ConnectionKey
    {
        /// <summary>Length of the text returned by <see cref="Compute"/> (SHA-256 as lower-case hex).</summary>
        public const int Length = 64;

        /// <summary>
        /// Lower-case hex SHA-256 of the connection strings (order matters: the first one is the main database) and the
        /// additional database names (case and order do not matter). Same input gives the same key; the input cannot be
        /// read back from it.
        /// </summary>
        public static string Compute(IEnumerable<string> connections, IEnumerable<string> extraDatabases)
        {
            string text = string.Join("\n", (connections ?? new string[0]).Select(c => c ?? ""))
                        + "\n#"
                        + string.Join("|", (extraDatabases ?? new string[0])
                              .Select(e => (e ?? "").ToLowerInvariant())
                              .OrderBy(e => e, StringComparer.Ordinal));

            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                var sb = new StringBuilder(Length);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>A short, file-name-safe part of a key (first 16 hex characters).</summary>
        public static string ShortName(string key)
        {
            key = key ?? "";
            return key.Length <= 16 ? key : key.Substring(0, 16);
        }
    }
}
