using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SqlTools.Parsing;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SqlTools.Detection
{
    internal sealed class PropertyInsertion
    {
        public int Position;
        public string Text;
        public string PropertyName;
    }

    /// <summary>Works out where and what to insert for "Add property to class". Pure text in, text out (no editor types), so it is testable.</summary>
    internal static class ClassEditor
    {
        private static readonly HashSet<string> DroppedModifiers = new HashSet<string> { "override", "virtual", "abstract", "new", "sealed", "extern", "unsafe", "required" };

        public static PropertyInsertion BuildInsertion(string source, string className, string column, string csharpType, bool attributedWhenEmpty)
        {
            var root = CSharpSyntaxTree.ParseText(source).GetRoot();
            var type = root.DescendantNodes().OfType<TypeDeclarationSyntax>()
                .Where(t => t.Identifier.ValueText == className)
                .OrderByDescending(t => t.Members.OfType<PropertyDeclarationSyntax>().Count())     // a partial class: the part that has the properties
                .FirstOrDefault();
            if (type == null) return null;

            var props = type.Members.OfType<PropertyDeclarationSyntax>()
                .Where(p => p.ExplicitInterfaceSpecifier == null && !p.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword))).ToList();

            bool IsSkipped(PropertyDeclarationSyntax p) => ResultClassIndex.FindAttribute(p.AttributeLists, ResultClassIndex.SkipAttributes) != null;

            var template = props.LastOrDefault(p => !IsSkipped(p) && !IsSubItem(p) &&
                                                    ResultClassIndex.FindAttribute(p.AttributeLists, ResultClassIndex.ColumnAttributes) != null)
                           ?? props.LastOrDefault(p => !IsSkipped(p));

            bool attributed = template != null
                ? ResultClassIndex.FindAttribute(template.AttributeLists, ResultClassIndex.ColumnAttributes) != null
                : attributedWhenEmpty;

            // name
            string name = SqlResultMapping.Identifier(attributed ? SqlResultMapping.PascalCase(column) : column);
            var taken = new HashSet<string>(
                type.Members.OfType<PropertyDeclarationSyntax>().Select(p => p.Identifier.ValueText)
                    .Concat(type.Members.OfType<FieldDeclarationSyntax>().SelectMany(f => f.Declaration.Variables).Select(v => v.Identifier.ValueText)),
                StringComparer.OrdinalIgnoreCase);
            string unique = name;
            for (int n = 2; taken.Contains(unique.TrimStart('@')); n++) unique = name + n;

            // text
            string nl = source.Contains("\r\n") ? "\r\n" : "\n";
            string indent = template != null ? IndentAt(source, template.SpanStart) : IndentAt(source, type.SpanStart) + "    ";
            var lines = new List<string>();

            if (template != null)
            {
                foreach (var list in template.AttributeLists)
                {
                    var db = list.Attributes.FirstOrDefault(a => ResultClassIndex.Matches(a, ResultClassIndex.ColumnAttributes));
                    if (db != null)
                    {
                        var parts = new List<string> { "\"" + Escape(column) + "\"" };
                        if (db.ArgumentList != null)
                            parts.AddRange(db.ArgumentList.Arguments.Where(a => a.NameColon != null).Select(a => a.ToString()));   // tableName: "..."
                        lines.Add("[" + db.Name + "(" + string.Join(", ", parts) + ")]");
                    }
                    else if (list.Attributes.All(a => (a.ArgumentList == null || a.ArgumentList.Arguments.Count == 0) &&
                                                      !ResultClassIndex.Matches(a, ResultClassIndex.SkipAttributes)))
                    {
                        lines.Add(list.ToString());                                                                                 // [DataMember], [ObservableProp]
                    }
                }
            }
            else if (attributed)
            {
                lines.Add("[" + ResultClassIndex.ColumnAttributes[0] + "(\"" + Escape(column) + "\")]");
            }

            string modifiers = template != null
                ? string.Join(" ", template.Modifiers.Select(m => m.ValueText).Where(m => !DroppedModifiers.Contains(m)))
                : "public";
            string accessors = "{ get; set; }";
            if (template?.AccessorList != null && template.AccessorList.Accessors.All(a => a.Body == null && a.ExpressionBody == null))
                accessors = Regex.Replace(template.AccessorList.ToString(), @"\s+", " ");
            lines.Add(modifiers + " " + csharpType + " " + unique + " " + accessors);

            string block = string.Join(nl, lines.Select(l => indent + l));

            // position
            if (template != null)
            {
                int pos = template.Span.End;
                int eol = pos;
                while (eol < source.Length && source[eol] != '\r' && source[eol] != '\n') eol++;
                string rest = source.Substring(pos, eol - pos).Trim();
                if (rest.Length == 0 || rest.StartsWith("//")) pos = eol;               // after a trailing // comment
                return new PropertyInsertion { Position = pos, Text = nl + block, PropertyName = unique };
            }

            int close = type.CloseBraceToken.SpanStart;
            int lineStart = LineStart(source, close);
            if (source.Substring(lineStart, close - lineStart).Trim().Length == 0)
                return new PropertyInsertion { Position = lineStart, Text = block + nl, PropertyName = unique };
            return new PropertyInsertion { Position = close, Text = nl + block + nl, PropertyName = unique };
        }

        private static bool IsSubItem(PropertyDeclarationSyntax p)
        {
            var a = ResultClassIndex.FindAttribute(p.AttributeLists, ResultClassIndex.ColumnAttributes);
            return a?.ArgumentList != null && a.ArgumentList.Arguments.Any(x =>
                x.NameEquals?.Name.Identifier.ValueText == "Treatment" && x.Expression.ToString().EndsWith("SubItem", StringComparison.Ordinal));
        }

        private static int LineStart(string s, int pos)
        {
            while (pos > 0 && s[pos - 1] != '\n' && s[pos - 1] != '\r') pos--;
            return pos;
        }

        private static string IndentAt(string s, int pos)
        {
            int start = LineStart(s, pos), e = start;
            while (e < s.Length && (s[e] == ' ' || s[e] == '\t')) e++;
            return s.Substring(start, e - start);
        }

        private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}