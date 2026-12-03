using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SqlTools.Detection
{
    internal enum FormatStyle { Raw, Verbatim }

    /// <summary>
    /// Where the SQL text of a string sits in the editor, when the string can be re-written safely: one multi-line raw
    /// string or one verbatim string, interpolated or not. Regular "..." strings and "a" + b concatenations return null.
    /// </summary>
    internal sealed class FormatTarget
    {
        public int Start;            // first character of the text between the quotes
        public int End;              // just before the closing quote(s)
        public FormatStyle Style;
        public bool Interpolated;

        public static FormatTarget From(SyntaxNode node)
        {
            switch (node)
            {
                case LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.StringLiteralExpression):
                    {
                        var tok = lit.Token;
                        string t = tok.Text;
                        if (tok.IsKind(SyntaxKind.MultiLineRawStringLiteralToken))
                        {
                            int q = 0;
                            while (q < t.Length && t[q] == '"') q++;
                            return new FormatTarget { Start = tok.SpanStart + q, End = tok.Span.End - q, Style = FormatStyle.Raw };
                        }
                        return t.StartsWith("@\"") && t.Length >= 3 && t.EndsWith("\"")
                            ? new FormatTarget { Start = tok.SpanStart + 2, End = tok.Span.End - 1, Style = FormatStyle.Verbatim }
                            : null;
                    }
                case InterpolatedStringExpressionSyntax ise:
                    {
                        string start = ise.StringStartToken.Text;
                        FormatStyle style;
                        if (start.Contains("\"\"\"")) style = FormatStyle.Raw;
                        else if (start.Contains("@")) style = FormatStyle.Verbatim;
                        else return null;
                        return new FormatTarget
                        {
                            Start = ise.StringStartToken.Span.End,
                            End = ise.StringEndToken.SpanStart,
                            Style = style,
                            Interpolated = true
                        };
                    }
            }
            return null;
        }
    }
}