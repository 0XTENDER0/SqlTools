using SqlTools.Parsing;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SqlTools.Schema
{
    /// <summary>
    /// Writes a db.ini (the counterpart of <see cref="ConnectionIniReader"/>): the password is encrypted with Windows
    /// DPAPI for the current user, as UTF-8 text without extra entropy, which is what the reader expects.
    /// Does file I/O: call it off the UI thread (the folder may be a network share).
    /// </summary>
    internal static class ConnectionIniFile
    {
        /// <summary>"DPAPI:base64" for the password, or "" for an empty one.</summary>
        public static string ProtectPassword(string password)
        {
            if (string.IsNullOrEmpty(password)) return "";
            byte[] bytes = new UTF8Encoding(false).GetBytes(password);
            try
            {
                byte[] blob = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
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

            string temp = null;
            try
            {
                path = PathFor(folder, connection.Name);
                if (File.Exists(path) && !overwrite) { error = path + " already exists."; return false; }

                Directory.CreateDirectory(folder);
                string[] lines = ConnectionIniWriter.BuildLines(connection, ProtectPassword(connection.Password));
                string text = string.Join(Environment.NewLine, lines) + Environment.NewLine;

                // the temp name must not look like db.*.ini, or the reader could pick up a half-written file
                temp = Path.Combine(folder, "~" + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(temp, text, new UTF8Encoding(false));

                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                temp = null;

                ConnectionIniReader.Invalidate();
                return true;
            }
            catch (Exception ex)
            {
                error = "Could not write " + (path ?? "the file") + ": " + ex.Message;
                return false;
            }
            finally
            {
                if (temp != null)
                {
                    try { File.Delete(temp); } catch (Exception) { }
                }
            }
        }
    }
}
