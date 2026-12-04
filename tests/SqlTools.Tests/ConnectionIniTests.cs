using SqlTools.Parsing;
using System.Linq;
using System.Text;

namespace SqlTools.Tests
{
    /// <summary>db.ini parsing, writing (text only) and password decoding, plus the schema cache key. The DPAPI call itself is Windows-only and is not tested here.</summary>
    internal static class ConnectionIniTests
    {
        public static void Run()
        {
            var ok = ConnectionIniParser.Parse(new[] { "POWER_SIPPER", "elbers", "sa", "DPAPI:AAAA" }, out var err);
            T.Check(ok != null && err == null, "ini: four lines parse");
            T.Eq("POWER_SIPPER", ok?.Server, "ini: server");
            T.Eq("elbers", ok?.Database, "ini: database");
            T.Eq("sa", ok?.User, "ini: user");
            T.Eq("DPAPI:AAAA", ok?.EncryptedPassword, "ini: password line kept raw");

            var messy = ConnectionIniParser.Parse(new[] { "\uFEFF", "# my server", "  SRV\\SQLEXPRESS  ", "; catalog", " erp ", "", "" }, out err);
            T.Eq("SRV\\SQLEXPRESS", messy?.Server, "ini: BOM, blank lines before the server, comments and padding are ignored");
            T.Eq("erp", messy?.Database, "ini: database after a comment line");
            T.Eq("", messy?.User, "ini: blank user means Windows authentication");
            T.Eq("", messy?.EncryptedPassword, "ini: no password line");

            var noPassword = ConnectionIniParser.Parse(new[] { "srv", "db", "bob" }, out err);
            T.Eq("bob", noPassword?.User, "ini: user without a password line");
            T.Eq("", noPassword?.EncryptedPassword, "ini: missing password line is empty");

            T.Check(ConnectionIniParser.Parse(new string[0], out err) == null && err != null, "ini: empty file is an error");
            T.Check(ConnectionIniParser.Parse(new[] { "srv" }, out err) == null && err != null, "ini: missing catalog is an error");
            T.Check(ConnectionIniParser.Parse(new[] { "srv", "" }, out err) == null && err != null, "ini: empty catalog is an error");
            T.Check(ConnectionIniParser.Parse(null, out err) == null && err != null, "ini: null input does not throw");

            T.Eq("p@ss wörd", ConnectionIniParser.DecodePasswordBytes(Encoding.UTF8.GetBytes("p@ss wörd")), "ini: UTF-8 password");
            T.Eq("secret", ConnectionIniParser.DecodePasswordBytes(Encoding.Unicode.GetBytes("secret")), "ini: UTF-16 password");
            T.Eq("a", ConnectionIniParser.DecodePasswordBytes(Encoding.Unicode.GetBytes("a")), "ini: one-character UTF-16 password");
            T.Eq("ab", ConnectionIniParser.DecodePasswordBytes(Encoding.UTF8.GetBytes("ab")), "ini: two-character UTF-8 password is not mistaken for UTF-16");
            T.Eq("", ConnectionIniParser.DecodePasswordBytes(new byte[0]), "ini: empty password");

            WriterTests();
            KeyTests();
        }

        private static void WriterTests()
        {
            T.Eq("db.ini", ConnectionIniWriter.FileNameFor(""), "ini writer: main file name");
            T.Eq("db.ini", ConnectionIniWriter.FileNameFor(null), "ini writer: null name is the main file");
            T.Eq("db.archive.ini", ConnectionIniWriter.FileNameFor(" archive "), "ini writer: extra file name");

            var good = new NewIniConnection { Server = " SRV\\SQLEXPRESS ", Database = "erp", User = "reader", Password = "pw" };
            T.Eq(null, ConnectionIniWriter.Validate(good), "ini writer: valid SQL login");
            T.Eq(null, ConnectionIniWriter.Validate(new NewIniConnection { Server = "srv", Database = "erp" }), "ini writer: valid Windows authentication");
            T.Eq(null, ConnectionIniWriter.Validate(new NewIniConnection { Server = "srv", Database = "erp", Name = "archive_2020-a" }), "ini writer: valid extra name");

            T.Check(ConnectionIniWriter.Validate(null) != null, "ini writer: null is rejected");
            T.Check(ConnectionIniWriter.Validate(new NewIniConnection { Database = "erp" }) != null, "ini writer: server is required");
            T.Check(ConnectionIniWriter.Validate(new NewIniConnection { Server = "srv" }) != null, "ini writer: database is required");
            T.Check(ConnectionIniWriter.Validate(new NewIniConnection { Server = "srv\nx", Database = "erp" }) != null, "ini writer: line break in server");
            T.Check(ConnectionIniWriter.Validate(new NewIniConnection { Server = "srv", Database = "e\rrp" }) != null, "ini writer: line break in database");
            T.Check(ConnectionIniWriter.Validate(new NewIniConnection { Server = "#srv", Database = "erp" }) != null, "ini writer: a # value would be read as a comment");
            T.Check(ConnectionIniWriter.Validate(new NewIniConnection { Server = "srv", Database = ";erp" }) != null, "ini writer: a ; value would be read as a comment");
            T.Check(ConnectionIniWriter.Validate(new NewIniConnection { Server = "srv", Database = "erp", Password = "pw" }) != null, "ini writer: a password needs a user");
            T.Check(ConnectionIniWriter.Validate(new NewIniConnection { Server = "srv", Database = "erp", Name = "a/b" }) != null, "ini writer: path characters in the name");
            T.Check(ConnectionIniWriter.Validate(new NewIniConnection { Server = "srv", Database = "erp", Name = "a b" }) != null, "ini writer: space in the name");
            T.Check(ConnectionIniWriter.Validate(new NewIniConnection { Server = "srv", Database = "erp", Name = new string('a', 41) }) != null, "ini writer: name too long");

            // what is written must read back the same
            var lines = ConnectionIniWriter.BuildLines(good, "DPAPI:AAAA");
            T.Eq(4, lines.Length, "ini writer: four lines");
            var back = ConnectionIniParser.Parse(lines, out var err);
            T.Check(back != null && err == null, "ini writer: output parses");
            T.Eq("SRV\\SQLEXPRESS", back?.Server, "ini writer: server is trimmed and round-trips");
            T.Eq("erp", back?.Database, "ini writer: database round-trips");
            T.Eq("reader", back?.User, "ini writer: user round-trips");
            T.Eq("DPAPI:AAAA", back?.EncryptedPassword, "ini writer: password line round-trips");

            T.Check(!new NewIniConnection().CurrentUserOnly, "ini writer: machine scope is the default (same as our internal tooling)");

            var win = ConnectionIniParser.Parse(ConnectionIniWriter.BuildLines(new NewIniConnection { Server = "srv", Database = "erp" }, ""), out err);
            T.Check(win != null && win.User == "" && win.EncryptedPassword == "", "ini writer: Windows authentication round-trips (blank user and password lines)");
            T.Check(!lines.Any(l => l.StartsWith("#") || l.StartsWith(";")), "ini writer: no comment lines");
        }

        private static void KeyTests()
        {
            string conn = "Data Source=srv;Initial Catalog=erp;User ID=sa;Password=Sup3rS3cret!";
            string key = ConnectionKey.Compute(new[] { conn }, new[] { "Archive" });
            T.Eq(ConnectionKey.Length, key.Length, "key: SHA-256 hex length");
            T.Check(key.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')), "key: lower-case hex only");
            T.Check(!key.Contains("Sup3rS3cret") && !key.Contains("srv"), "key: does not contain the connection string");
            T.Eq(key, ConnectionKey.Compute(new[] { conn }, new[] { "Archive" }), "key: stable");
            T.Eq(key, ConnectionKey.Compute(new[] { conn }, new[] { "ARCHIVE" }), "key: database names ignore case");
            T.Eq(ConnectionKey.Compute(new[] { conn }, new[] { "A", "b" }), ConnectionKey.Compute(new[] { conn }, new[] { "B", "a" }), "key: database names ignore order");
            T.Check(key != ConnectionKey.Compute(new[] { conn.Replace("Sup3rS3cret!", "other") }, new[] { "Archive" }), "key: a different password gives a different key");
            T.Check(key != ConnectionKey.Compute(new[] { conn }, new string[0]), "key: different extra databases give a different key");
            T.Check(ConnectionKey.Compute(new[] { "a", "b" }, null) != ConnectionKey.Compute(new[] { "b", "a" }, null), "key: the first connection is the main one, so order matters");
            T.Check(ConnectionKey.Compute(null, null).Length == ConnectionKey.Length, "key: null input does not throw");
            T.Eq(16, ConnectionKey.ShortName(key).Length, "key: short name for the cache file");
            T.Eq("abc", ConnectionKey.ShortName("abc"), "key: short name of a short key");
        }
    }
}
