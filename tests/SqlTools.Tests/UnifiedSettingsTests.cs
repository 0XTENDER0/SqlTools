using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using SqlTools.Options;
using SqlTools.Parsing;

namespace SqlTools.Tests
{
    /// <summary>
    /// U1/U2: the Visual Studio 2026 settings page. Everything that can be checked without Visual Studio: the id rules, value
    /// conversion, the registration file against the real <c>SqlToolsOptionPageGrid</c> source, and the packaging of the extension.
    /// What cannot (that VS accepts the file and shows the page) is listed in TODO.md under V12.
    /// </summary>
    internal static class UnifiedSettingsTests
    {
        private enum Sample { Alpha, MatchTyped }

        public static void Run()
        {
            IdTests();
            ValueTests();
            ConnectionListTests();
            ManifestTests();
            PackagingTests();
        }

        // ------------------------------------------------------------------------------------------------ repository paths

        internal static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "SqlTools.sln"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("SqlTools.sln not found above " + AppContext.BaseDirectory);
        }

        internal static string GridSource() => Path.Combine(RepoRoot(), "SqlTools", "Options", "SqlToolsOptionPageGrid.cs");
        internal static string ManifestFile() => Path.Combine(RepoRoot(), "SqlTools", "UnifiedSettings", "sqlToolsPlusPlus.registration.json");

        /// <summary>Resolves a constant used as a default (HoleCheckSettings.DefaultWrappers) from the compiled code.</summary>
        internal static string Constant(string typeName, string member)
        {
            var type = typeof(HoleCheckSettings).Assembly.GetTypes().FirstOrDefault(t => t.Name == typeName);
            var field = type?.GetField(member, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            return field != null && field.IsLiteral ? field.GetRawConstantValue() as string : null;
        }

        /// <summary>Used by "dotnet run -- --write-manifest".</summary>
        internal static void WriteManifest()
        {
            string json = ManifestGenerator.Generate(GridSource(), Constant);
            Directory.CreateDirectory(Path.GetDirectoryName(ManifestFile()));
            File.WriteAllText(ManifestFile(), json, new System.Text.UTF8Encoding(false));
            Console.WriteLine("Wrote " + ManifestFile());
        }

        // ------------------------------------------------------------------------------------------------ ids

        private static void IdTests()
        {
            T.Eq("enableColoring", UnifiedSettingIds.CamelCase("EnableColoring"), "ids: camelCase");
            T.Eq("x", UnifiedSettingIds.CamelCase("X"), "ids: single letter");
            T.Eq("already", UnifiedSettingIds.CamelCase("already"), "ids: lower stays");
            T.Eq("sqlToolsPlusPlus.detection.enableColoring", UnifiedSettingIds.Moniker("Detection", "EnableColoring"), "ids: moniker");
            T.Eq("sqlToolsPlusPlus.schema.connectionIniFolder", UnifiedSettingIds.Moniker("Database schema", "ConnectionIniFolder"), "ids: group with a space");
            T.Check(UnifiedSettingIds.Moniker("Nope", "X") == null, "ids: unknown group has no moniker");
            T.Eq(5, UnifiedSettingIds.Groups.Count, "ids: the five groups of the old page");
            T.Eq("Detection,IntelliSense,Database schema,Syntax,Interpolated values",
                 string.Join(",", UnifiedSettingIds.Groups.Select(g => g.Key)), "ids: groups keep the order of the old page (U2)");
        }

        // ------------------------------------------------------------------------------------------------ values

        private static void ValueTests()
        {
            T.Eq("true", UnifiedSettingValues.Format(true), "values: bool true");
            T.Eq("false", UnifiedSettingValues.Format(false), "values: bool false");
            T.Eq("24", UnifiedSettingValues.Format(24), "values: int");
            T.Eq("matchTyped", UnifiedSettingValues.Format(Sample.MatchTyped), "values: enum is camelCase");
            T.Eq("a;b", UnifiedSettingValues.Format("a;b"), "values: string as is");
            T.Eq("", UnifiedSettingValues.Format(null), "values: null is empty");

            object v;
            T.Check(UnifiedSettingValues.TryParse(typeof(bool), "true", out v) && (bool)v, "values: parse true");
            T.Check(UnifiedSettingValues.TryParse(typeof(bool), "False", out v) && !(bool)v, "values: parse the registry's False");
            T.Check(!UnifiedSettingValues.TryParse(typeof(bool), "yes", out _), "values: bool rejects yes");
            T.Check(!UnifiedSettingValues.TryParse(typeof(bool), null, out _), "values: bool rejects null");

            T.Check(UnifiedSettingValues.TryParse(typeof(int), " 12 ", out v) && (int)v == 12, "values: int with spaces");
            T.Check(!UnifiedSettingValues.TryParse(typeof(int), "12h", out _), "values: int rejects text");
            T.Check(!UnifiedSettingValues.TryParse(typeof(int), "", out _), "values: int rejects empty (keeps the old value)");

            T.Check(UnifiedSettingValues.TryParse(typeof(Sample), "matchTyped", out v) && (Sample)v == Sample.MatchTyped, "values: enum camelCase");
            T.Check(UnifiedSettingValues.TryParse(typeof(Sample), "MatchTyped", out v) && (Sample)v == Sample.MatchTyped, "values: enum PascalCase from the registry");
            T.Check(UnifiedSettingValues.TryParse(typeof(Sample), "ALPHA", out v) && (Sample)v == Sample.Alpha, "values: enum ignores case");
            T.Check(!UnifiedSettingValues.TryParse(typeof(Sample), "7", out _), "values: enum rejects a number");
            T.Check(!UnifiedSettingValues.TryParse(typeof(Sample), "Alpha, MatchTyped", out _), "values: enum rejects a flag list");
            T.Check(!UnifiedSettingValues.TryParse(typeof(Sample), "unknown", out _), "values: enum rejects an unknown member");
            T.Check(!UnifiedSettingValues.TryParse(typeof(Sample), "", out _), "values: enum rejects empty");

            T.Check(UnifiedSettingValues.TryParse(typeof(string), null, out v) && (string)v == "", "values: null string is empty");
            T.Check(UnifiedSettingValues.TryParse(typeof(string), " keep spaces ", out v) && (string)v == " keep spaces ", "values: strings are not trimmed");

            // a round trip for every type
            foreach (var sample in new object[] { true, false, 0, 24, -1, Sample.Alpha, Sample.MatchTyped, "", "Server=a;Database=b" })
            {
                bool ok = UnifiedSettingValues.TryParse(sample.GetType(), UnifiedSettingValues.Format(sample), out var back);
                T.Check(ok && Equals(sample, back), "values: round trip " + sample.GetType().Name + " " + sample);
            }
        }

        // ------------------------------------------------------------------------------------------------ connection list

        private static void ConnectionListTests()
        {
            T.Eq(0, ConnectionList.Split(null).Length, "connections: null");
            T.Eq(0, ConnectionList.Split("  \r\n ").Length, "connections: blank");
            T.Eq("a|b", string.Join("|", ConnectionList.Split("a\nb")), "connections: lines");
            T.Eq("a|b", string.Join("|", ConnectionList.Split("a\r\n\r\nb\r\n")), "connections: CRLF and empty lines");
            T.Eq("Server=x;Database=y|Server=z", string.Join("|", ConnectionList.Split("Server=x;Database=y || Server=z")), "connections: || on one line");
            T.Eq("a|b|c", string.Join("|", ConnectionList.Split("a||b\nc")), "connections: both separators");
            T.Eq("a", string.Join("|", ConnectionList.Split("# old || backup\n// other\na")), "connections: a comment line is dropped whole, even with ||");
            T.Eq("a|b", string.Join("|", ConnectionList.Split("a || || b ||")), "connections: empty entries");
            T.Eq("Data Source=|DataDirectory|\\x.mdf", string.Join("|", ConnectionList.Split("Data Source=|DataDirectory|\\x.mdf")), "connections: a single | in a connection string is not a separator");
            T.Eq("Password=#abc;Server=s", string.Join("|", ConnectionList.Split("Password=#abc;Server=s")), "connections: # inside is kept");
        }

        // ------------------------------------------------------------------------------------------------ the registration file

        private static void ManifestTests()
        {
            List<ManifestGenerator.Setting> settings;
            string generated;
            try
            {
                settings = ManifestGenerator.Read(GridSource(), Constant);
                generated = ManifestGenerator.Generate(GridSource(), Constant);
            }
            catch (Exception ex)
            {
                T.Check(false, "manifest: generator runs on SqlToolsOptionPageGrid.cs", ex.Message);
                return;
            }
            T.Check(settings.Count >= 30, "manifest: found the options", settings.Count + " options");

            // 1. the file in the repository is what the generator makes
            string onDisk = File.Exists(ManifestFile()) ? File.ReadAllText(ManifestFile()) : null;
            T.Check(onDisk != null, "manifest: registration file exists", ManifestFile());
            T.Check(onDisk != null && Normalize(onDisk) == Normalize(generated),
                    "manifest: file is up to date with SqlToolsOptionPageGrid.cs", "run: cd tests/SqlTools.Tests && dotnet run -- --write-manifest");

            // 2. it is valid JSON (comments allowed) and has the expected shape
            JsonDocument doc;
            try { doc = JsonDocument.Parse(generated, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }); }
            catch (Exception ex) { T.Check(false, "manifest: valid JSON", ex.Message); return; }
            var props = doc.RootElement.GetProperty("properties");
            var cats = doc.RootElement.GetProperty("categories");

            T.Eq(settings.Count, props.EnumerateObject().Count(), "manifest: one entry per option");
            T.Eq(settings.Count, settings.Select(s => s.Id).Distinct().Count(), "manifest: ids are unique");

            // 3. categories (U2)
            T.Check(cats.TryGetProperty(UnifiedSettingIds.Root, out _), "manifest: root category");
            foreach (var g in UnifiedSettingIds.Groups)
            {
                string id = UnifiedSettingIds.GroupId(g.Key);
                T.Check(cats.TryGetProperty(id, out var c) && c.GetProperty("title").GetString() == g.Key, "manifest: category " + g.Key);
                T.Check(settings.Any(s => s.Group == g.Key), "manifest: group " + g.Key + " is not empty");
            }
            foreach (var p in props.EnumerateObject())
            {
                string group = p.Name.Substring(0, p.Name.LastIndexOf('.'));
                T.Check(cats.TryGetProperty(group, out _), "manifest: category exists for " + p.Name);
            }

            // 4. every option
            var byId = settings.ToDictionary(s => s.Id);
            foreach (var s in settings)
            {
                var e = props.GetProperty(s.Id);
                string name = s.Property;

                T.Check(!string.IsNullOrWhiteSpace(e.GetProperty("title").GetString()), "manifest: title of " + name);
                T.Check(!string.IsNullOrWhiteSpace(e.GetProperty("description").GetString()), "manifest: description of " + name);

                string type = e.GetProperty("type").GetString();
                T.Eq(s.IsBool ? "boolean" : "string", type, "manifest: type of " + name);

                var def = e.GetProperty("default");
                if (s.IsBool)
                {
                    T.Check(def.ValueKind == JsonValueKind.True || def.ValueKind == JsonValueKind.False, "manifest: bool default of " + name);
                }
                else
                {
                    T.Eq(JsonValueKind.String, def.ValueKind, "manifest: text default of " + name);
                    if (s.IsInt)
                        T.Check(UnifiedSettingValues.TryParse(typeof(int), def.GetString(), out _), "manifest: number default parses: " + name);
                }

                if (s.IsEnum)
                {
                    var values = e.GetProperty("enum").EnumerateArray().Select(x => x.GetString()).ToList();
                    var labels = e.GetProperty("enumItemLabels").EnumerateArray().Select(x => x.GetString()).ToList();
                    T.Eq(values.Count, labels.Count, "manifest: one label per choice of " + name);
                    T.Check(values.Contains(def.GetString()), "manifest: enum default is one of the choices: " + name);
                    T.Check(labels.All(l => !string.IsNullOrWhiteSpace(l)), "manifest: choice labels of " + name);
                    T.Eq(values.Count, values.Distinct().Count(), "manifest: choices are unique: " + name);
                }
                else
                {
                    T.Check(!e.TryGetProperty("enum", out _), "manifest: no enum on " + name);
                }

                if (s.EnabledWhenProperty != null)
                {
                    T.Check(byId.ContainsKey(s.EnabledWhenId) && byId[s.EnabledWhenId].IsBool, "manifest: enableWhen of " + name + " is a bool option");
                    T.Check(s.EnabledWhenId != s.Id, "manifest: " + name + " does not depend on itself");
                    T.Eq("${config:" + s.EnabledWhenId + "}=='true'", e.GetProperty("enableWhen").GetString(), "manifest: enableWhen text of " + name);
                }
                else
                {
                    T.Check(!e.TryGetProperty("enableWhen", out _), "manifest: no enableWhen on " + name);
                }
            }

            // 5. order inside each group follows the page (increasing, unique)
            foreach (var g in UnifiedSettingIds.Groups)
            {
                var orders = settings.Where(s => s.Group == g.Key).Select(s => s.Order).ToList();
                T.Check(orders.SequenceEqual(orders.OrderBy(x => x)) && orders.Distinct().Count() == orders.Count, "manifest: order in " + g.Key);
            }

            // 6. things that are decided by what the code really does
            T.Eq("sqlToolsPlusPlus.detection.enableColoring", UnifiedSettingIds.Moniker("Detection", "EnableColoring"), "manifest: pinned id (renaming breaks saved settings)");
            T.Check(byId.ContainsKey("sqlToolsPlusPlus.schema.connectionIniFolder"), "manifest: connection folder option");
            T.Check(byId.ContainsKey("sqlToolsPlusPlus.values.valueWrappers"), "manifest: value wrappers option");
            T.Eq(HoleCheckSettings.DefaultWrappers, props.GetProperty("sqlToolsPlusPlus.values.valueWrappers").GetProperty("default").GetString(), "manifest: wrapper default is the code constant");
            T.Eq("smart", props.GetProperty("sqlToolsPlusPlus.detection.detectionSensitivity").GetProperty("default").GetString(), "manifest: sensitivity default");
            T.Eq("24", props.GetProperty("sqlToolsPlusPlus.schema.autoRefreshHours").GetProperty("default").GetString(), "manifest: refresh default");
            T.Eq("sqlToolsPlusPlus.schema.enableDiagnostics", byId["sqlToolsPlusPlus.schema.checkUnqualifiedColumns"].EnabledWhenId, "manifest: bare column check depends on diagnostics");
            T.Eq("sqlToolsPlusPlus.values.enableValueChecks", byId["sqlToolsPlusPlus.values.warnUnwrappedValues"].EnabledWhenId, "manifest: unwrapped warning depends on value checks");
            T.Eq("sqlToolsPlusPlus.intellisense.enableAutoCompleteSuggestions", byId["sqlToolsPlusPlus.intellisense.keywordCasing"].EnabledWhenId, "manifest: casing depends on auto-complete");
            T.Check(byId["sqlToolsPlusPlus.schema.enableQuickInfo"].EnabledWhenProperty == null, "manifest: hover info does not depend on anything");
        }

        private static string Normalize(string text) => text.Replace("\r\n", "\n").TrimEnd();

        // ------------------------------------------------------------------------------------------------ packaging (drop VS 2022, VS 2026 only)

        private static void PackagingTests()
        {
            string root = RepoRoot();
            string csproj = File.ReadAllText(Path.Combine(root, "SqlTools", "SqlTools.csproj"));
            string package = File.ReadAllText(Path.Combine(root, "SqlTools", "SqlToolsPackage.cs"));
            var manifest = XDocument.Load(Path.Combine(root, "SqlTools", "source.extension.vsixmanifest"));
            XNamespace ns = "http://schemas.microsoft.com/developer/vsx-schema/2011";

            // the settings file is shipped and registered under the same path
            T.Check(csproj.Contains("UnifiedSettings\\sqlToolsPlusPlus.registration.json") && csproj.Contains("IncludeInVSIX"), "package: csproj puts the registration file into the VSIX");
            T.Check(package.Contains("[ProvideSettingsManifest(PackageRelativeManifestFile = @\"UnifiedSettings\\sqlToolsPlusPlus.registration.json\")]"), "package: the package registers the settings manifest");

            // Visual Studio 2026 only
            var target = manifest.Descendants(ns + "InstallationTarget").Single();
            string range = (string)target.Attribute("Version");
            T.Check(range.StartsWith("[18.") && !range.Contains("17."), "package: install target starts at Visual Studio 2026", range);
            var version = new Version(((string)manifest.Descendants(ns + "Identity").Single().Attribute("Version")));
            T.Check(version.Major >= 4, "package: extension version is 4 or higher (VS 2022 support dropped)", version.ToString());
            T.Check(!manifest.ToString().Contains("MPF.16.0"), "package: no dependency on the Visual Studio 2019 MPF component");
            T.Check(manifest.Descendants(ns + "Prerequisite").All(p => ((string)p.Attribute("Version")).StartsWith("[18.")), "package: prerequisites start at 18");

            string sdk = PackageVersion(csproj, "Microsoft.VisualStudio.SDK");
            string tools = PackageVersion(csproj, "Microsoft.VSSDK.BuildTools");
            T.Check(sdk != null && sdk.StartsWith("18."), "package: Microsoft.VisualStudio.SDK is version 18", sdk);
            T.Check(tools != null && tools.StartsWith("18."), "package: Microsoft.VSSDK.BuildTools is version 18", tools);
            T.Eq(sdk, tools, "package: SDK and build tools have the same version");
            T.Check(csproj.Contains("<TargetFramework>net48</TargetFramework>"), "package: still .NET Framework 4.8 (in-process extensions in VS 2026)");

            string info = File.ReadAllText(Path.Combine(root, "SqlTools", "Properties", "AssemblyInfo.cs"));
            T.Check(info.Contains("AssemblyVersion(\"" + version.Major + "." + version.Minor + "." + version.Build + ".0\")"), "package: AssemblyInfo version matches the manifest", version.ToString());
        }

        private static string PackageVersion(string csproj, string id)
        {
            var doc = XDocument.Parse(csproj);
            return doc.Descendants("PackageReference").Where(p => (string)p.Attribute("Include") == id).Select(p => (string)p.Attribute("Version")).FirstOrDefault();
        }
    }
}
