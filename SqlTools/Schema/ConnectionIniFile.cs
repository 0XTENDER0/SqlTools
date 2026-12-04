using SqlTools.Parsing;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SqlTools.Schema
{
    /// <summary>
    /// Writes a db.ini (the counterpart of <see cref="ConnectionIniReader"/>): the password is encrypted with Windows
    /// DPAPI, as UTF-8 text without extra entropy, "DPAPI:" + base64. By default with the machine scope, the same
    /// as the PowerShell script and the reader of our internal tooling (so the file works in both); optionally
    /// with the current-user scope.
    /// Does file I/O: call it off the UI thread (the folder may be a network share).
    /// </summary>
    internal static class ConnectionIniFile
    {
        /// <summary>"DPAPI:base64" for the password, or "" for an empty one.</summary>
        public static string ProtectPassword(string password, bool currentUserOnly = false)
        {
            if (string.IsNullOrEmpty(password)) return "";
            byte[] bytes = new UTF8Encoding(false).GetBytes(password);
            try
            {
                byte[] blob = ProtectedData.Protect(bytes, null, currentUserOnly ? DataProtectionScope.CurrentUser : DataProtectionScope.LocalMachine);
                return ConnectionIniParser.DpapiPrefix + Convert.ToBase64String(blob);
            }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }

        public static string PathFor(string folder, string name) =>
            Path.Combine((folder ?? "").Trim(), ConnectionIniWriter.FileNameFor(name));

        /// <summary>
        /// Creates the folder if needed and writes the file (temp file, then move/replace, so a crash never leaves half a file).
        /// Returns false with a message when it could not. An existing file is only replaced when <paramref name="overwrite"/> is set.
        /// </summary>
        public static bool TrySave(string folder, NewIniConnection connection, bool overwrite, out string path, out string error)
        {
            path = null;
            error = ConnectionIniWriter.Validate(connection);
            if (error != null) return false;

            folder = (folder ?? "").Trim();
            if (folder.Length == 0) { error = "Choose the folder for the file."; return false; }

            try
            {
                path = PathFor(folder, connection.Name);
                if (File.Exists(path) && !overwrite) { error = path + " already exists."; return false; }

                string[] lines = ConnectionIniWriter.BuildLines(connection, ProtectPassword(connection.Password, connection.CurrentUserOnly));
                string text = string.Join(Environment.NewLine, lines) + Environment.NewLine;

                // temp file + replace; the temp name does not look like db.*.ini, so the reader never picks up a half-written file
                AtomicFile.WriteAllText(path, text, new UTF8Encoding(false));

                ConnectionIniReader.Invalidate();
                return true;
            }
            catch (Exception ex)
            {
                error = "Could not write " + (path ?? "the file") + ": " + ex.Message;
                return false;
            }
        }
    }
}
