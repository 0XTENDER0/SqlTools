using System;
using System.IO;
using System.Text;
using System.Threading;

namespace SqlTools.Parsing
{
    /// <summary>
    /// Writes a file so that a reader (or a crash) never sees half of it: the text goes to a temp file in the same
    /// folder, is flushed to disk, and then replaces the target in one step. Temp names start with "~" and end with
    /// ".tmp" so they never match patterns such as db.*.ini or schema-*.json.
    /// No VS types: it can be tested anywhere.
    /// </summary>
    internal static class AtomicFile
    {
        public const string TempPrefix = "~";
        public const string TempSuffix = ".tmp";

        /// <summary>Creates the folder if needed, then writes <paramref name="path"/> atomically (replacing an existing file).</summary>
        public static void WriteAllText(string path, string text, Encoding encoding)
        {
            string full = Path.GetFullPath(path);
            string dir = Path.GetDirectoryName(full);
            Directory.CreateDirectory(dir);

            string temp = Path.Combine(dir, TempPrefix + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N") + TempSuffix);
            try
            {
                byte[] preamble = encoding.GetPreamble();
                byte[] body = encoding.GetBytes(text ?? "");
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(preamble, 0, preamble.Length);
                    stream.Write(body, 0, body.Length);
                    stream.Flush(true);                 // on disk before it becomes the real file
                }

                Commit(temp, full);
                temp = null;
            }
            finally
            {
                if (temp != null)
                {
                    try { File.Delete(temp); } catch (Exception) { }
                }
            }
        }

        /// <summary>
        /// Reads a file without blocking a writer that wants to replace it (a plain ReadAllText forbids rename/delete
        /// while it is open, which would make the atomic replace fail).
        /// </summary>
        public static string ReadAllText(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                return reader.ReadToEnd();
        }

        /// <summary>Deletes temp files that a crashed write left behind (only those older than <paramref name="olderThan"/>). Never throws.</summary>
        public static void DeleteStaleTemps(string folder, TimeSpan olderThan)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
                DateTime limit = DateTime.UtcNow - olderThan;
                foreach (string file in Directory.GetFiles(folder, TempPrefix + "*" + TempSuffix))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) < limit) File.Delete(file);
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
        }

        private static void Commit(string temp, string target)
        {
            // another process (a second VS, a virus scanner, a backup tool) may hold the target open for a moment
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(target)) File.Replace(temp, target, null);
                    else File.Move(temp, target);
                    return;
                }
                catch (IOException) when (attempt < 4)
                {
                    Thread.Sleep(50 * (attempt + 1));
                }
            }
        }
    }
}
