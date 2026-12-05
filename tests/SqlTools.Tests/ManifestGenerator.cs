using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SqlTools.Options;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SqlTools.Tests
{
    /// <summary>
    /// <para>
    /// Builds the Visual Studio 2026 registration file (UnifiedSettings/sqlToolsPlusPlus.registration.json) from the source of
    /// <c>SqlToolsOptionPageGrid</c>, so the option texts, defaults and choices exist in one place only.
    /// Regenerate with:  cd tests/SqlTools.Tests &amp;&amp; dotnet run -- --write-manifest
    /// The tests fail when the file in the repository is not what this produces.
    /// </para>
    /// <para>
    /// Only schema keys that shipping extensions are known to use are written: title, description, type (boolean / string),
    /// default, order, enum, enumItemLabels, enableWhen (Roslyn), and, from the Python Tools registration file (microsoft/PTVS,
    /// PythonTools.registration.json): "$schema", "placements" (a setting shown in a category other than the one in its id),
    /// categories with "order", "legacyOptionPageId" and "commands" ({ "vsct": { text, set, id } } = a button for a menu command).
    /// Numbers are string settings (see <see cref="UnifiedSettingValues"/>); no shipping file with "type": "integer" was found.
    /// </para>
    /// </summary>
    internal static class ManifestGenerator
    {
        public const string GridClass = "SqlToolsOptionPageGrid";

        internal sealed class Setting
        {
            public string Property, Group, Id, Title, Description, TypeName, DefaultText, EnabledWhenProperty, EnabledWhenId, SubGroup;
            public UnifiedSettingIds.SubGroupInfo SubGroupInfo;
            public bool IsEnum, IsBool, IsInt;
            public List<KeyValuePair<string, string>> Choices;      // JSON value, label
            public int Order;
        }

        /// <summary>Reads the grid source. <paramref name="constants"/> resolves a default such as HoleCheckSettings.DefaultWrappers (type name, member name) to its value.</summary>
        public static List<Setting> Read(string gridSourcePath, Func<string, string, string> constants)
        {
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(gridSourcePath));
            var root = tree.GetRoot();

            var enums = new Dictionary<string, List<KeyValuePair<string, string>>>();
            foreach (var e in root.DescendantNodes().OfType<EnumDeclarationSyntax>())
            {
                var members = new List<KeyValuePair<string, string>>();
                foreach (var m in e.Members)
                {
                    string label = StringArg(m.AttributeLists, "Description") ?? Humanize(m.Identifier.Text);
                    members.Add(new KeyValuePair<string, string>(UnifiedSettingIds.CamelCase(m.Identifier.Text), label));
                }
                enums[e.Identifier.Text] = members;
            }

            var cls = root.DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault(c => c.Identifier.Text == GridClass)
                      ?? throw new InvalidOperationException("class " + GridClass + " not found in " + gridSourcePath);

            var result = new List<Setting>();
            foreach (var p in cls.Members.OfType<PropertyDeclarationSyntax>())
            {
                if (!p.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword))) continue;
                string name = p.Identifier.Text;

                string category = StringArg(p.AttributeLists, "Category") ?? throw Missing(name, "[Category]");
                string display = StringArg(p.AttributeLists, "DisplayName") ?? throw Missing(name, "[DisplayName]");
                string description = StringArg(p.AttributeLists, "Description") ?? throw Missing(name, "[Description]");
                string id = UnifiedSettingIds.Moniker(category, name)
                            ?? throw new InvalidOperationException("Option " + name + ": the category \"" + category + "\" is not one of the groups in UnifiedSettingIds.Groups.");
                if (p.Initializer == null) throw Missing(name, "an initialiser (the default value)");

                string typeName = p.Type.ToString();
                var s = new Setting
                {
                    Property = name,
                    Group = category,
                    Id = id,
                    Title = display,
                    Description = description,
                    TypeName = typeName,
                    IsBool = typeName == "bool",
                    IsInt = typeName == "int",
                    IsEnum = enums.ContainsKey(typeName),
                    EnabledWhenProperty = EnabledWhen(p.AttributeLists),
                    SubGroup = UnifiedSettingArg(p.AttributeLists, "SubGroup")
                };
                if (s.SubGroup != null)
                {
                    s.SubGroupInfo = UnifiedSettingIds.FindSubGroup(category, s.SubGroup)
                        ?? throw new InvalidOperationException("Option " + name + ": SubGroup \"" + s.SubGroup + "\" is not a sub-group of \"" + category + "\" in UnifiedSettingIds.SubGroups.");
                }
                if (!s.IsBool && !s.IsInt && !s.IsEnum && typeName != "string")
                    throw new InvalidOperationException("Option " + name + ": type " + typeName + " is not supported by the settings page (bool, int, string or an enum).");

                s.DefaultText = DefaultOf(p.Initializer.Value, s, enums, constants, name);
                if (s.IsEnum) s.Choices = enums[typeName];
                result.Add(s);
            }

            // order: by group, then declaration order inside the group
            foreach (var g in UnifiedSettingIds.Groups)
            {
                int n = 0;
                foreach (var s in result.Where(x => x.Group == g.Key)) s.Order = n++ * 10;
            }
            var byProperty = result.ToDictionary(x => x.Property);
            foreach (var s in result.Where(x => x.EnabledWhenProperty != null))
            {
                if (!byProperty.TryGetValue(s.EnabledWhenProperty, out var gate))
                    throw new InvalidOperationException("Option " + s.Property + ": EnabledWhen names " + s.EnabledWhenProperty + ", which is not an option.");
                if (!gate.IsBool)
                    throw new InvalidOperationException("Option " + s.Property + ": EnabledWhen must name a bool option, " + gate.Property + " is " + gate.TypeName + ".");
                s.EnabledWhenId = gate.Id;
            }
            return result;
        }

        public static string Generate(string gridSourcePath, Func<string, string, string> constants)
        {
            var settings = Read(gridSourcePath, constants);
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  // GENERATED from SqlTools/Options/SqlToolsOptionPageGrid.cs. Do not edit by hand; run in tests/SqlTools.Tests:\n");
            sb.Append("  //     dotnet run -- --write-manifest\n");
            sb.Append("  // Setting ids are stored in the roaming profile: never rename one after a release.\n");
            sb.Append("  \"$schema\": \"https://aka.ms/unified-settings-experience/registration/schema\",\n");
            sb.Append("  \"properties\": {\n");

            var ordered = new List<Setting>();
            foreach (var g in UnifiedSettingIds.Groups) ordered.AddRange(settings.Where(x => x.Group == g.Key).OrderBy(x => x.Order));

            for (int i = 0; i < ordered.Count; i++)
            {
                var s = ordered[i];
                sb.Append("    ").Append(Q(s.Id)).Append(": {\n");
                sb.Append("      \"title\": ").Append(Q(s.Title)).Append(",\n");
                sb.Append("      \"description\": ").Append(Q(s.Description)).Append(",\n");
                sb.Append("      \"type\": \"").Append(s.IsBool ? "boolean" : "string").Append("\",\n");
                if (s.IsEnum)
                {
                    sb.Append("      \"enum\": [ ").Append(string.Join(", ", s.Choices.Select(c => Q(c.Key)))).Append(" ],\n");
                    sb.Append("      \"enumItemLabels\": [ ").Append(string.Join(", ", s.Choices.Select(c => Q(c.Value)))).Append(" ],\n");
                }
                sb.Append("      \"default\": ").Append(s.IsBool ? s.DefaultText : Q(s.DefaultText)).Append(",\n");
                if (s.SubGroupInfo != null)
                    sb.Append("      \"placements\": [ { \"category\": ").Append(Q(s.SubGroupInfo.Id)).Append(", \"order\": ").Append(s.Order).Append(" } ]");
                else
                    sb.Append("      \"order\": ").Append(s.Order);
                if (s.EnabledWhenId != null)
                    sb.Append(",\n      \"enableWhen\": ").Append(Q("${config:" + s.EnabledWhenId + "}=='true'"));
                sb.Append("\n    }").Append(i < ordered.Count - 1 ? "," : "").Append("\n");
            }
            sb.Append("  },\n");
            sb.Append("  \"categories\": {\n");
            sb.Append("    ").Append(Q(UnifiedSettingIds.Root)).Append(": { \"title\": ").Append(Q(UnifiedSettingIds.RootTitle))
              .Append(", \"legacyOptionPageId\": ").Append(Q(UnifiedSettingIds.LegacyOptionPageId)).Append(" }");
            foreach (var g in UnifiedSettingIds.Groups)
            {
                sb.Append(",\n    ").Append(Q(UnifiedSettingIds.GroupId(g.Key))).Append(": { \"title\": ").Append(Q(g.Key))
                  .Append(", \"order\": ").Append(UnifiedSettingIds.GroupOrder(g.Key)).Append(" }");
                int n = 0;
                foreach (var sub in UnifiedSettingIds.SubGroups.Where(x => x.Group == g.Key))
                {
                    sb.Append(",\n    ").Append(Q(sub.Id)).Append(": {\n");
                    sb.Append("      \"title\": ").Append(Q(sub.Title)).Append(",\n");
                    sb.Append("      \"order\": ").Append(100 + 10 * n++);
                    var commands = UnifiedSettingIds.Commands.Where(c => c.CategoryId == sub.Id).ToList();
                    if (commands.Count > 0)
                    {
                        sb.Append(",\n      \"commands\": [\n");
                        for (int i = 0; i < commands.Count; i++)
                            sb.Append("        { \"vsct\": { \"text\": ").Append(Q(commands[i].Text)).Append(", \"set\": ").Append(Q(commands[i].CommandSet))
                              .Append(", \"id\": ").Append(commands[i].CommandId.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(" } }")
                              .Append(i < commands.Count - 1 ? ",\n" : "\n");
                        sb.Append("      ]");
                    }
                    sb.Append("\n    }");
                }
            }
            sb.Append("\n  }\n}\n");
            return sb.ToString();
        }

        // ---------------------------------------------------------------------------------------------------- helpers

        private static string DefaultOf(ExpressionSyntax e, Setting s, Dictionary<string, List<KeyValuePair<string, string>>> enums,
                                        Func<string, string, string> constants, string property)
        {
            switch (e)
            {
                case LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.TrueLiteralExpression): return "true";
                case LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.FalseLiteralExpression): return "false";
                case LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.NumericLiteralExpression):
                    return Convert.ToString(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
                case LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.StringLiteralExpression):
                    return lit.Token.ValueText;
                case MemberAccessExpressionSyntax m:
                    {
                        string owner = m.Expression.ToString(), member = m.Name.Identifier.Text;
                        if (enums.TryGetValue(owner, out var members))
                        {
                            string json = UnifiedSettingIds.CamelCase(member);
                            if (!members.Any(x => x.Key == json)) throw new InvalidOperationException("Option " + property + ": " + owner + "." + member + " is not a member of the enum.");
                            return json;
                        }
                        string value = constants(owner.Split('.').Last(), member);
                        return value ?? throw new InvalidOperationException("Option " + property + ": cannot resolve the default " + m + " (pass it in the constants resolver).");
                    }
                default:
                    throw new InvalidOperationException("Option " + property + ": the default \"" + e + "\" must be a literal, an enum member or a constant (Type.Member).");
            }
        }

        private static string StringArg(SyntaxList<AttributeListSyntax> lists, string attributeName)
        {
            foreach (var a in lists.SelectMany(l => l.Attributes))
            {
                string n = a.Name.ToString();
                if (n != attributeName && n != attributeName + "Attribute") continue;
                var arg = a.ArgumentList?.Arguments.FirstOrDefault()?.Expression;
                if (arg is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression)) return lit.Token.ValueText;
            }
            return null;
        }

        /// <summary>A string-literal named argument of [UnifiedSetting(...)], for example SubGroup = "Connection".</summary>
        private static string UnifiedSettingArg(SyntaxList<AttributeListSyntax> lists, string argumentName)
        {
            foreach (var a in lists.SelectMany(l => l.Attributes))
            {
                string n = a.Name.ToString();
                if (n is not "UnifiedSetting" and not "UnifiedSettingAttribute") continue;
                foreach (var arg in a.ArgumentList?.Arguments ?? default)
                {
                    if (arg.NameEquals?.Name.Identifier.Text != argumentName) continue;
                    if (arg.Expression is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression)) return lit.Token.ValueText;
                    throw new InvalidOperationException(argumentName + " must be written as a string literal, found " + arg.Expression);
                }
            }
            return null;
        }

        private static string EnabledWhen(SyntaxList<AttributeListSyntax> lists)
        {
            foreach (var a in lists.SelectMany(l => l.Attributes))
            {
                string n = a.Name.ToString();
                if (n is not "UnifiedSetting" and not "UnifiedSettingAttribute") continue;
                foreach (var arg in a.ArgumentList?.Arguments ?? default)
                {
                    if (arg.NameEquals?.Name.Identifier.Text != "EnabledWhen") continue;
                    if (arg.Expression is InvocationExpressionSyntax inv && inv.Expression.ToString() == "nameof" && inv.ArgumentList.Arguments.Count == 1)
                        return inv.ArgumentList.Arguments[0].Expression.ToString();
                    throw new InvalidOperationException("EnabledWhen must be written as nameof(Option), found " + arg.Expression);
                }
            }
            return null;
        }

        private static InvalidOperationException Missing(string property, string what) =>
            new InvalidOperationException("Option " + property + " has no " + what + "; every option of the page needs one for the settings page.");

        private static string Humanize(string pascal)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < pascal.Length; i++)
            {
                if (i > 0 && char.IsUpper(pascal[i])) sb.Append(' ').Append(char.ToLowerInvariant(pascal[i]));
                else sb.Append(pascal[i]);
            }
            return sb.ToString();
        }

        private static readonly JsonSerializerOptions Quoting = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        private static string Q(string text) => JsonSerializer.Serialize(text, Quoting);
    }
}
