using SqlTools.Parsing;
using System.Text;

namespace SqlTools.Tests
{
    /// <summary>db.ini parsing and password decoding. The DPAPI call itself is Windows-only and is not tested here.</summary>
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
        }
    }
}
