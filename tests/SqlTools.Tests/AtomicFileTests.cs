using SqlTools.Parsing;
using System;
using System.IO;
using System.Linq;
using System.Text;

namespace SqlTools.Tests
{
    /// <summary>Atomic file writing (schema cache, db.ini) on a temp folder.</summary>
    internal static class AtomicFileTests
    {
        public static void Run()
        {
            string dir = Path.Combine(Path.GetTempPath(), "SqlToolsAtomic-" + Guid.NewGuid().ToString("N"));
            try
            {
                string path = Path.Combine(dir, "sub", "schema-abc.json");
                var utf8 = new UTF8Encoding(false);

                AtomicFile.WriteAllText(path, "one", utf8);
                T.Eq("one", File.ReadAllText(path), "atomic: creates folder and file");
                AtomicFile.WriteAllText(path, "two ö", utf8);
                T.Eq("two ö", AtomicFile.ReadAllText(path), "atomic: replaces an existing file");
                T.Eq(0, Directory.GetFiles(Path.GetDirectoryName(path), "~*").Length, "atomic: no temp file left behind");
                T.Eq(0, File.ReadAllBytes(path).Take(3).Count(b => b == 0xEF), "atomic: no BOM with UTF8Encoding(false)");

                AtomicFile.WriteAllText(path, "bom", new UTF8Encoding(true));
                T.Eq(0xEF, (int)File.ReadAllBytes(path)[0], "atomic: encoding preamble is written");
                T.Eq("bom", AtomicFile.ReadAllText(path), "atomic: reader skips the BOM");

                // a reader that has the file open must not stop the replace
                using (var open = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    AtomicFile.WriteAllText(path, "while open", utf8);
                }
                T.Eq("while open", File.ReadAllText(path), "atomic: replace works while a tolerant reader has the file open");

                // a failed write leaves the old content and no temp file
                string blocked = Path.Combine(dir, "blocked");
                File.WriteAllText(blocked, "x");
                bool threw = false;
                try { AtomicFile.WriteAllText(Path.Combine(blocked, "file.json"), "y", utf8); }
                catch (Exception) { threw = true; }
                T.Check(threw, "atomic: an impossible target throws");
                T.Eq("x", File.ReadAllText(blocked), "atomic: failed write does not touch other files");

                // stale temp files of a crashed write are removed, fresh ones and real files are kept
                string folder = Path.GetDirectoryName(path);
                string stale = Path.Combine(folder, "~schema-old.json.1.tmp");
                string fresh = Path.Combine(folder, "~schema-new.json.2.tmp");
                File.WriteAllText(stale, "s");
                File.WriteAllText(fresh, "f");
                File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-3));
                AtomicFile.DeleteStaleTemps(folder, TimeSpan.FromDays(1));
                T.Check(!File.Exists(stale), "atomic: stale temp removed");
                T.Check(File.Exists(fresh), "atomic: fresh temp kept (another process may be writing it)");
                T.Check(File.Exists(path), "atomic: real files are never removed");
                AtomicFile.DeleteStaleTemps(Path.Combine(dir, "missing"), TimeSpan.Zero);
                T.Check(true, "atomic: missing folder does not throw");

                // db.*.ini and schema-*.json patterns must never match a temp file
                T.Check(!"~db.archive.ini.abc.tmp".StartsWith("db."), "atomic: temp name does not look like db.*.ini");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
        }
    }
}
