using System;
using System.Collections.Generic;
using System.Text;

namespace SqlTools.Parsing
{
    /// <summary>What the user typed in the "Create db.ini" dialog. The password is plain text here and never leaves the process.</summary>
    internal sealed class NewIniConnection
    {
        public string Server = "";
        public string Database = "";
        /// <summary>Empty = Windows authentication.</summary>
        public string User = "";
        public string Password = "";
        /// <summary>Empty = the main file (db.ini); otherwise db.&lt;Name&gt;.ini, an additional database.</summary>
        public string Name = "";
        /// <summary>
        /// false (default) = DPAPI machine scope: any account on this machine can decrypt, which is what our other tools expect.
        /// true = only the current Windows user can decrypt.
        /// </summary>
        public bool CurrentUserOnly { get; set; }
    }

    /// <summary>
    /// The text side of creating a db.ini: file name, validation and the four lines. The reverse of
    /// <see cref="ConnectionIniParser"/>. No file access and no encryption here, so it can be tested anywhere.
    /// The file deliberately has no comment lines and exactly the four positional lines, so other tools that read
    /// the same file line by line still understand it.
    /// </summary>
    internal static class ConnectionIniWriter
    {
        public const int MaxNameLength = 40;

        /// <summary>"db.ini" for the main database, "db.&lt;name&gt;.ini" for an additional one.</summary>
        public static string FileNameFor(string name)
        {
            name = (name ?? "").Trim();
            return name.Length == 0 ? "db.ini" : "db." + name + ".ini";
        }

        /// <summary>Returns a message for the user, or null when everything is acceptable.</summary>
        public static string Validate(NewIniConnection c)
        {
            if (c == null) return "Nothing to save.";

            string server = (c.Server ?? "").Trim();
            string database = (c.Database ?? "").Trim();
            string user = (c.User ?? "").Trim();
            string name = (c.Name ?? "").Trim();

            if (server.Length == 0) return "Enter the server (for example MYSERVER\\SQLEXPRESS).";
            if (database.Length == 0) return "Enter the database (initial catalog).";

            string problem = CheckValue(server, "Server") ?? CheckValue(database, "Database") ?? CheckValue(user, "User");
            if (problem != null) return problem;

            if (user.Length == 0 && !string.IsNullOrEmpty(c.Password))
                return "A password needs a user. Clear the password, or enter a user name for SQL Server authentication.";

            if (name.Length > 0)
            {
                if (name.Length > MaxNameLength) return "The name of the additional database is too long (maximum " + MaxNameLength + " characters).";
                foreach (char ch in name)
                {
                    bool ok = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '_' || ch == '-';
                    if (!ok) return "The name of the additional database may only contain letters, digits, '_' and '-' (it becomes part of the file name db.<name>.ini).";
                }
            }
            return null;
        }

        private static string CheckValue(string value, string label)
        {
            if (value.Length == 0) return null;
            foreach (char ch in value)
                if (char.IsControl(ch)) return label + " contains a line break or control character.";
            // the reader treats these as comment lines, so the value would silently disappear
            if (value[0] == '#' || value[0] == ';') return label + " cannot start with '#' or ';' (those lines are comments in a db.ini).";
            return null;
        }

        /// <summary>
        /// The four lines of the file: server, catalog, user, password. <paramref name="passwordLine"/> is the already
        /// encrypted "DPAPI:..." text, or empty.
        /// </summary>
        public static string[] BuildLines(NewIniConnection c, string passwordLine)
        {
            return new[]
            {
                (c.Server ?? "").Trim(),
                (c.Database ?? "").Trim(),
                (c.User ?? "").Trim(),
                passwordLine ?? ""
            };
        }
    }
}
