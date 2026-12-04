using SqlTools.Parsing;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace SqlTools.Schema
{
    /// <summary>
    /// Finds connection strings in a folder the user chose in the options: "db.ini" is the main connection, any
    /// "db.*.ini" (db.archive.ini ...) are additional ones. The password in those files is encrypted with Windows DPAPI:
    /// machine scope by default (what "Create SQL Tools db.ini..." writes, same as our internal tooling) or current-user
    /// scope. Either way a copied file is useless on another machine. Both scopes are accepted here.
    ///
    /// Read() never blocks: the folder may be a slow network share and callers include the UI thread. It returns what
    /// is cached and refreshes in the background; Changed is raised when the result differs.
    /// </summary>
    internal static class ConnectionIniReader
    {
        public const string MainFile = "db.ini";
        public const string ExtraFilePattern = "db.*.ini";

        private static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(5);
        private static readonly string[] None = new string[0];

        private static readonly object Gate = new object();
        private static string _folder;
        private static string[] _result;            // null = not loaded yet
        private static string _signature;
        private static string _error;
        private static DateTime _checkedUtc = DateTime.MinValue;
        private static bool _refreshing;

        /// <summary>Raised (on a background thread) when the connection strings found in the folder changed.</summary>
        public static event Action Changed;

        /// <summary>
        /// Raised (on a background thread) when the problem text changed after a read: the new problem (null = no problem
        /// any more) and how many usable connection strings the folder gave. Used to show db.ini problems to the user.
        /// </summary>
        public static event Action<string, int> ProblemChanged;

        /// <summary>Why the last read found nothing usable (missing folder, bad file, password that cannot be decrypted), or null.</summary>
        public static string LastError { get { lock (Gate) return _error; } }

        /// <summary>Forget the "checked recently" state so the next Read looks at the disk again.</summary>
        public static void Invalidate()
        {
            lock (Gate) { _checkedUtc = DateTime.MinValue; _signature = null; }
        }

        /// <summary>
        /// The connection strings found in the folder; an empty array when there is nothing usable (see <see cref="LastError"/>);
        /// null while the first read is still running.
        /// </summary>
        public static string[] Read(string folder)
        {
            folder = (folder ?? "").Trim();
            if (folder.Length == 0) return None;

            bool start = false;
            string[] result;
            lock (Gate)
            {
                SwitchFolderLocked(folder);
                result = _result;
                if (!_refreshing && DateTime.UtcNow - _checkedUtc >= RecheckInterval)
                {
                    _refreshing = true;
                    start = true;
                }
            }

            if (start) Task.Run(() => RefreshGuarded(folder));
            return result;
        }

        /// <summary>Reads the disk now, on the calling thread (for the "Refresh schema" command, which runs off the UI thread).</summary>
        public static string[] ReadFresh(string folder)
        {
            folder = (folder ?? "").Trim();
            if (folder.Length == 0) return None;
            lock (Gate) SwitchFolderLocked(folder);
            Refresh(folder);
            lock (Gate) return _result ?? None;
        }

        private static void SwitchFolderLocked(string folder)
        {
            if (string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase)) return;
            _folder = folder;
            _result = null;
            _signature = null;
            _error = null;
            _checkedUtc = DateTime.MinValue;
        }

        private static void RefreshGuarded(string folder)
        {
            try { Refresh(folder); }
            catch (Exception) { /* Refresh records its own errors */ }
            finally { lock (Gate) _refreshing = false; }
        }

        private static void Refresh(string folder)
        {
            string[] found = None;
            string error = null;
            string signature = "";

            try
            {
                if (!Directory.Exists(folder))
                {
                    error = "The connection folder does not exist or cannot be reached: " + folder;
                }
                else
                {
                    var files = FindFiles(folder);
                    signature = string.Join("|", files.Select(f => f + "@" + File.GetLastWriteTimeUtc(f).Ticks));

                    lock (Gate)
                    {
                        if (!string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase)) return;   // the option changed meanwhile
                        if (_result != null && signature == _signature)
                        {
                            _checkedUtc = DateTime.UtcNow;      // nothing changed: keep the decrypted result
                            return;
                        }
                    }

                    if (files.Count == 0)
                    {
                        error = "No " + MainFile + " found in " + folder;
                    }
                    else
                    {
                        var list = new List<string>();
                        var problems = new List<string>();
                        foreach (var file in files)
                        {
                            string text = BuildConnectionString(file, out string problem);
                            if (text != null) list.Add(text);
                            else problems.Add(Path.GetFileName(file) + ": " + problem);
                        }
                        found = list.ToArray();
                        if (problems.Count > 0) error = string.Join("\n", problems);
                    }
                }
            }
            catch (Exception ex)
            {
                found = None;
                error = "Could not read the connection folder: " + ex.Message;
            }

            bool changed;
            bool problemChanged;
            lock (Gate)
            {
                if (!string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase)) return;
                changed = _result == null || !_result.SequenceEqual(found);
                problemChanged = !string.Equals(_error, error, StringComparison.Ordinal);
                _result = found;
                _signature = signature;
                _error = error;
                _checkedUtc = DateTime.UtcNow;
            }

            // report first, so the user sees "db.ini is broken" before the schema service reacts to the change
            if (problemChanged)
            {
                try { ProblemChanged?.Invoke(error, found.Length); } catch (Exception) { }
            }
            if (changed)
            {
                try { Changed?.Invoke(); } catch (Exception) { }
            }
        }

        private static List<string> FindFiles(string folder)
        {
            var files = new List<string>();
            string main = Path.Combine(folder, MainFile);
            if (File.Exists(main)) files.Add(main);
            files.AddRange(Directory.GetFiles(folder, ExtraFilePattern).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            return files;
        }

        private static string BuildConnectionString(string file, out string problem)
        {
            problem = null;
            var ini = ConnectionIniParser.Parse(File.ReadAllLines(file), out string parseError);
            if (ini == null) { problem = parseError; return null; }

            var builder = new SqlConnectionStringBuilder { DataSource = ini.Server, InitialCatalog = ini.Database };
            if (ini.User.Length == 0)
            {
                builder.IntegratedSecurity = true;
            }
            else
            {
                if (!TryDecrypt(ini.EncryptedPassword, out string password, out problem)) return null;
                builder.UserID = ini.User;
                builder.Password = password;
            }
            return builder.ConnectionString;
        }

        private static bool TryDecrypt(string encoded, out string password, out string problem)
        {
            password = "";
            problem = null;
            if (string.IsNullOrEmpty(encoded)) return true;

            if (!encoded.StartsWith(ConnectionIniParser.DpapiPrefix, StringComparison.OrdinalIgnoreCase))
            {
                problem = "the password line must start with " + ConnectionIniParser.DpapiPrefix + " (plain-text passwords are not accepted; create the file with Tools > Create SQL Tools db.ini...).";
                return false;
            }

            byte[] blob;
            try { blob = Convert.FromBase64String(encoded.Substring(ConnectionIniParser.DpapiPrefix.Length).Trim()); }
            catch (FormatException) { problem = "the password after " + ConnectionIniParser.DpapiPrefix + " is not valid base64."; return false; }

            foreach (var scope in new[] { DataProtectionScope.LocalMachine, DataProtectionScope.CurrentUser })
            {
                try
                {
                    password = ConnectionIniParser.DecodePasswordBytes(ProtectedData.Unprotect(blob, null, scope));
                    return true;
                }
                catch (CryptographicException) { }
            }

            problem = "the password could not be decrypted. It was probably encrypted on another machine (or by another Windows user, if it was created for the current user only); create it again with Tools > Create SQL Tools db.ini....";
            return false;
        }
    }
}
