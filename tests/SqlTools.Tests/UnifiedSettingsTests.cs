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
    /// U1/U2/U3/U4: the Visual Studio 2026 settings page and the removal of the old options page. Everything that can be checked without Visual Studio: the id rules, value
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
            LegacyTests();
            ManifestTests();
            PackagingTests();
            OldPageRemovedTests();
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

            // U4: sub-groups, group order
            T.Eq(100, UnifiedSettingIds.GroupOrder("Detection"), "ids: first group order");
            T.Eq(140, UnifiedSettingIds.GroupOrder("Interpolated values"), "ids: last group order");
            T.Eq(-1, UnifiedSettingIds.GroupOrder("Nope"), "ids: unknown group has no order");
            T.Eq("connection,checks,resultClasses", string.Join(",", UnifiedSettingIds.SubGroups.Select(x => x.IdSegment)), "ids: sub-groups of the schema group");
            T.Eq("sqlToolsPlusPlus.schema.connection", UnifiedSettingIds.FindSubGroup("Database schema", "Connection").Id, "ids: sub-group id");
            T.Check(UnifiedSettingIds.FindSubGroup("Detection", "Connection") == null, "ids: a sub-group belongs to its own group only");
            T.Check(UnifiedSettingIds.SubGroups.All(x => UnifiedSettingIds.GroupId(x.Group) != null), "ids: every sub-group names a real group");
            T.Eq(UnifiedSettingIds.SubGroups.Count, UnifiedSettingIds.SubGroups.Select(x => x.Id).Distinct().Count(), "ids: sub-group ids are unique");
        }

        // ------------------------------------------------------------------------------------------------ the old page's values (U3, U4)

        private static void LegacyTests()
        {
            var number = new LegacyOptions.Option("AutoRefreshHours", typeof(int), 24);
            var flag = new LegacyOptions.Option("EnableColoring", typeof(bool), true);
            var mode = new LegacyOptions.Option("KeywordCasing", typeof(Sample), Sample.Alpha);
            var text = new LegacyOptions.Option("ConnectionIniFolder", typeof(string), "");
            object v;

            // what the DialogPage wrote: "True"/"False", digits, member names, text
            T.Check(LegacyOptions.TryImport(flag, "False", out v) && (bool)v == false, "legacy: a changed bool is imported");
            T.Check(!LegacyOptions.TryImport(flag, "True", out _), "legacy: a bool at its default counts as not set");
            T.Check(LegacyOptions.TryImport(number, "12", out v) && (int)v == 12, "legacy: a changed number is imported");
            T.Check(LegacyOptions.TryImport(number, 6, out v) && (int)v == 6, "legacy: a number stored as a DWORD is imported too");
            T.Check(!LegacyOptions.TryImport(number, "24", out _), "legacy: a number at its default counts as not set");
            T.Check(!LegacyOptions.TryImport(number, "abc", out _), "legacy: text for a number is ignored");
            T.Check(LegacyOptions.TryImport(mode, "MatchTyped", out v) && (Sample)v == Sample.MatchTyped, "legacy: an enum by member name");
            T.Check(!LegacyOptions.TryImport(mode, "Gone", out _), "legacy: an enum member that does not exist is ignored");
            T.Check(LegacyOptions.TryImport(text, @"\\server\share", out v) && (string)v == @"\\server\share", "legacy: text as it is");
            T.Check(!LegacyOptions.TryImport(text, "", out _), "legacy: empty text counts as not set");
            T.Check(!LegacyOptions.TryImport(text, null, out _), "legacy: a missing value is ignored");

            var raw = new Dictionary<string, object> { ["AutoRefreshHours"] = "12", ["EnableColoring"] = "True", ["Unknown"] = "x", ["ConnectionIniFolder"] = @"C:\db" };
            var all = LegacyOptions.Importable(new[] { number, flag, mode, text }, raw);
            T.Eq(2, all.Count, "legacy: only changed, known options are importable");
            T.Check(all.ContainsKey("AutoRefreshHours") && all.ContainsKey("ConnectionIniFolder"), "legacy: the importable ones");
            T.Eq(0, LegacyOptions.Importable(new[] { number }, null).Count, "legacy: no registry values, nothing to import");

            // the hives of installed Visual Studio versions (U4: import from VS 2022)
            int major;
            T.Check(LegacyOptions.IsOlderVisualStudioHive("17.0_a1b2c3d4", out major) && major == 17, "hive: Visual Studio 2022");
            T.Check(LegacyOptions.IsOlderVisualStudioHive("16.0", out major) && major == 16, "hive: Visual Studio 2019 default instance");
            T.Check(!LegacyOptions.IsOlderVisualStudioHive("18.0_a1b2c3d4", out _), "hive: Visual Studio 2026 itself is not older");
            T.Check(!LegacyOptions.IsOlderVisualStudioHive("17.0_a1b2c3d4_Config", out _), "hive: the private configuration hive holds no user options");
            T.Check(!LegacyOptions.IsOlderVisualStudioHive("17.0Exp", out _), "hive: experimental instance");
            T.Check(!LegacyOptions.IsOlderVisualStudioHive("Setup", out _) && !LegacyOptions.IsOlderVisualStudioHive("", out _) && !LegacyOptions.IsOlderVisualStudioHive(null, out _), "hive: other keys");

            // the key the old page used must stay what the grid class is called (namespace + class name)
            T.Eq(@"DialogPage\" + "SqlTools.Options." + ManifestGenerator.GridClass, LegacyOptions.RegistryPath, "legacy: registry key = namespace and class name of the grid");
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

            // 4b. U4: sub-groups are placements, ids stay; buttons; legacy id; group order
            T.Eq("https://aka.ms/unified-settings-experience/registration/schema", doc.RootElement.GetProperty("$schema").GetString(), "manifest: $schema");
            T.Eq(UnifiedSettingIds.LegacyOptionPageId, cats.GetProperty(UnifiedSettingIds.Root).GetProperty("legacyOptionPageId").GetString(), "manifest: root category points to the old page id");
            T.Check(Guid.TryParse(UnifiedSettingIds.LegacyOptionPageId, out _) && !UnifiedSettingIds.LegacyOptionPageId.StartsWith("{"), "manifest: legacy page id is a GUID without braces (like the Python Tools file)");
            foreach (var g in UnifiedSettingIds.Groups)
                T.Eq(UnifiedSettingIds.GroupOrder(g.Key), cats.GetProperty(UnifiedSettingIds.GroupId(g.Key)).GetProperty("order").GetInt32(), "manifest: category order of " + g.Key);
            foreach (var sub in UnifiedSettingIds.SubGroups)
            {
                T.Check(cats.TryGetProperty(sub.Id, out var sc) && sc.GetProperty("title").GetString() == sub.Title && sc.TryGetProperty("order", out _), "manifest: sub-category " + sub.Title);
                T.Check(settings.Any(x => x.SubGroup == sub.Title), "manifest: sub-group " + sub.Title + " is not empty");
            }
            foreach (var s in settings)
            {
                var e = props.GetProperty(s.Id);
                if (s.SubGroupInfo == null)
                {
                    T.Check(e.TryGetProperty("order", out _) && !e.TryGetProperty("placements", out _), "manifest: " + s.Property + " is in its group with an order");
                    continue;
                }
                var pl = e.GetProperty("placements");
                T.Eq(1, pl.GetArrayLength(), "manifest: one placement for " + s.Property);
                T.Eq(s.SubGroupInfo.Id, pl[0].GetProperty("category").GetString(), "manifest: placement category of " + s.Property);
                T.Eq(s.Order, pl[0].GetProperty("order").GetInt32(), "manifest: placement order of " + s.Property);
                T.Check(!e.TryGetProperty("order", out _), "manifest: " + s.Property + " has its order in the placement only");
                T.Check(s.Id.StartsWith(UnifiedSettingIds.GroupId(s.Group) + "."), "manifest: placing " + s.Property + " in a sub-group did not change its id");
            }
            T.Eq(15, settings.Count(x => x.Group == "Database schema"), "manifest: the 15 schema options");
            T.Eq(15, settings.Count(x => x.Group == "Database schema" && x.SubGroupInfo != null), "manifest: every schema option is in a sub-group");
            T.Check(settings.Where(x => x.Group != "Database schema").All(x => x.SubGroupInfo == null), "manifest: other groups have no sub-groups");
            T.Eq("Connection", byId["sqlToolsPlusPlus.schema.connectionIniFolder"].SubGroup, "manifest: connection folder is in Connection");
            T.Eq("Checks and hover info", byId["sqlToolsPlusPlus.schema.enableQuickInfo"].SubGroup, "manifest: hover is in Checks and hover info");
            T.Eq("Result classes", byId["sqlToolsPlusPlus.schema.checkResultClasses"].SubGroup, "manifest: result class check is in Result classes");

            // buttons for Tools-menu commands: the command must exist in the vsct (set GUID + id)
            var vsct = XDocument.Load(Path.Combine(RepoRoot(), "SqlTools", "SqlToolsPackage.vsct"));
            XNamespace vns = "http://schemas.microsoft.com/VisualStudio/2005-10-18/CommandTable";
            var set = vsct.Descendants(vns + "GuidSymbol").Single(x => (string)x.Attribute("name") == "guidSqlToolsCmdSet");
            T.Eq(UnifiedSettingIds.CommandSetGuid, ((string)set.Attribute("value")).Trim('{', '}').ToLowerInvariant(), "manifest: button command set = vsct command set");
            var vsctIds = set.Elements(vns + "IDSymbol").Select(x => Convert.ToInt32((string)x.Attribute("value"), 16)).ToHashSet();
            T.Check(UnifiedSettingIds.Commands.Count >= 2, "manifest: buttons for Create db.ini and Refresh schema");
            foreach (var c in UnifiedSettingIds.Commands)
            {
                T.Check(vsctIds.Contains(c.CommandId), "manifest: button \"" + c.Text + "\" is a command of the vsct", "0x" + c.CommandId.ToString("X4"));
                T.Check(cats.TryGetProperty(c.CategoryId, out var cc) && cc.TryGetProperty("commands", out var arr) &&
                        arr.EnumerateArray().Any(a => a.GetProperty("vsct").GetProperty("id").GetInt32() == c.CommandId && a.GetProperty("vsct").GetProperty("set").GetString() == c.CommandSet),
                        "manifest: category has the button " + c.Text);
            }
            string package = File.ReadAllText(Path.Combine(RepoRoot(), "SqlTools", "SqlToolsPackage.cs"));
            T.Check(package.Contains("CreateDbIniCommandId = 0x0101") && package.Contains("RefreshSchemaCommandId = 0x0100"), "manifest: button ids are the package's command ids");
            T.Check(UnifiedSettingIds.Commands.Any(c => c.CommandId == 0x0101) && UnifiedSettingIds.Commands.Any(c => c.CommandId == 0x0100), "manifest: buttons are Create db.ini (0x0101) and Refresh schema (0x0100)");

            // numbers stay string settings until a shipping file with "type": "integer" is found
            T.Eq("string", props.GetProperty("sqlToolsPlusPlus.schema.autoRefreshHours").GetProperty("type").GetString(), "manifest: auto-refresh is still a string setting");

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

        // ------------------------------------------------------------------------------------------------ U3: the old options page is gone

        private static void OldPageRemovedTests()
        {
            string root = RepoRoot();
            string package = File.ReadAllText(Path.Combine(root, "SqlTools", "SqlToolsPackage.cs"));
            string csproj = File.ReadAllText(Path.Combine(root, "SqlTools", "SqlTools.csproj"));
            string grid = File.ReadAllText(GridSource());
            string bridge = File.ReadAllText(Path.Combine(root, "SqlTools", "Options", "UnifiedSettingsBridge.cs"));
            string options = File.ReadAllText(Path.Combine(root, "SqlTools", "Options", "SqlToolsOptions.cs"));

            T.Check(!package.Contains("ProvideOptionPage"), "U3: the package registers no options page");
            T.Check(!package.Contains("GetDialogPage"), "U3: the package does not create a DialogPage");
            T.Check(package.Contains("ProvideSettingsManifest"), "U3: the settings manifest stays registered");
            T.Check(!csproj.Contains("System.Design"), "U3: no System.Design reference (it was for the folder and multi-line editors)");
            T.Check(!csproj.Contains("<SubType>Component</SubType>"), "U3: the options class is no designer component any more");

            var cls = CSharpClass(grid, ManifestGenerator.GridClass);
            T.Check(cls != null && cls.BaseList == null, "U3: the options class has no base class", cls?.BaseList?.ToString());
            T.Check(!grid.Contains("DialogPage"), "U3: the options class is not a DialogPage");
            T.Check(!grid.Contains("OnApply") && !grid.Contains("Microsoft.VisualStudio.Shell"), "U3: no apply hook and no Visual Studio shell types in the options class");
            T.Check(!grid.Contains("[Editor(") && !grid.Contains("[Guid("), "U3: no editor or GUID attributes on the options class");
            T.Check(!bridge.Contains("SaveLegacy") && !bridge.Contains("SaveSettingsToStorage"), "U3: the bridge no longer mirrors into the old page");
            T.Check(!options.Contains("SaveSettingsToStorage") && !options.Contains("LoadSettingsFromStorage"), "U3: no storage calls of the old page");
            foreach (var file in Directory.GetFiles(Path.Combine(root, "SqlTools"), "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
                string text = File.ReadAllText(file);
                T.Check(!text.Contains("SaveSettingsToStorage") && !text.Contains("LoadSettingsFromStorage"), "U3: " + Path.GetFileName(file) + " does not use the old page's storage");
            }

            // the options still carry what the generator needs, and the old class name/namespace (it is the registry key of the old values)
            T.Check(grid.Contains("namespace SqlTools.Options") && grid.Contains("public class SqlToolsOptionPageGrid"), "U3: class name and namespace unchanged (old registry key)");
            T.Check(new FileInfo(Path.Combine(root, "SqlTools", "Options", "LegacyOptionsRegistry.cs")).Exists, "U3: the one-time migration reader exists");
            T.Check(package.Contains("LegacyOptions.DoneMarker") && package.Contains("bridge.LegacyMigrationComplete"), "U3: the migration is marked done only when it completed");
        }

        private static Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax CSharpClass(string source, string name) =>
            Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes()
                .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax>().FirstOrDefault(c => c.Identifier.Text == name);

        private static string PackageVersion(string csproj, string id)
        {
            var doc = XDocument.Parse(csproj);
            return doc.Descendants("PackageReference").Where(p => (string)p.Attribute("Include") == id).Select(p => (string)p.Attribute("Version")).FirstOrDefault();
        }
    }
}
