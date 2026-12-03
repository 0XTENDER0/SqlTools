using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using SqlTools.Parsing;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SqlTools.Detection
{
    internal sealed class DetectionSettings
    {
        public DetectionSensitivity Sensitivity = DetectionSensitivity.Smart;
        public NameHeuristics Names = NameHeuristics.Default;
    }

    /// <summary>
    /// Walks a C# syntax tree and produces one <see cref="SqlRegion"/> per string expression (a literal, an
    /// interpolated string, or a "a" + b + "c" concatenation), each tagged with how strongly its surroundings
    /// say "this is SQL".
    /// </summary>
    internal static class SqlRegionFinder
    {
        private static readonly Regex LanguageComment = new Regex(
            @"language\s*=\s*(t-?sql|sql|mssql|mysql|pgsql|postgre\w*|sqlite|plsql|oracle)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly HashSet<string> PassThroughMethods = new HashSet<string>(StringComparer.Ordinal)
        {
            "Replace", "Trim", "TrimEnd", "TrimStart", "ToString", "Normalize"
        };

        private static readonly HashSet<string> BuilderMethods = new HashSet<string>(StringComparer.Ordinal)
        {
            "Append", "AppendLine", "AppendFormat", "Insert"
        };

        /// <param name="within">Only look at string expressions overlapping this span (the visible lines, or the caret).</param>
        /// <param name="cache">Optional per-tree cache keyed by the start of each string expression, so repeated
        /// requests for overlapping spans don't rebuild (or re-highlight) the same region.</param>
        public static List<SqlRegion> Find(SyntaxNode root, DetectionSettings settings, TextSpan? within = null, IDictionary<int, SqlRegion> cache = null)
        {
            var regions = new List<SqlRegion>();
            var done = new HashSet<SyntaxNode>();
            IEnumerable<SyntaxNode> nodes = within.HasValue ? root.DescendantNodes(within.Value) : root.DescendantNodes();

            foreach (var node in nodes)
            {
                if (!IsStringExpression(node)) continue;
                var top = ChainRoot(node);
                if (!done.Add(top)) continue;

                SqlRegion region = null;
                if (cache != null)
                    lock (cache) cache.TryGetValue(top.SpanStart, out region);

                if (region == null)
                {
                    region = Build(top, settings);
                    if (region == null) continue;
                    if (cache != null) lock (cache) cache[top.SpanStart] = region;
                }
                regions.Add(region);
            }
            return regions;
        }

        // building the text

        private sealed class Collector
        {
            public readonly List<TextPart> Parts = new List<TextPart>();
            public int Raw;
            public int NonRaw;
            public bool HasLiteral;
            public int Pieces;          // number of string literals found
            public int Foreign;         // operands that are not string literals (variables, calls...)
            public bool Concat;         // a + b was involved
            public SyntaxNode Single;   // the one literal / interpolated string, when Pieces == 1
        }

        private static SqlRegion Build(SyntaxNode top, DetectionSettings settings)
        {
            var c = new Collector();
            Flatten(top, c);
            if (!c.HasLiteral) return null;

            var text = VirtualSqlText.Build(c.Parts, c.Raw > 0 && c.NonRaw == 0);
            var tier = DetectHint(top, settings);
            var region = SqlRegion.Create(text, tier, settings.Sensitivity);
            region.ResultType = ResultTypeOf(top);
            region.Format = c.Concat || c.Foreign > 0 || c.Pieces != 1 ? null : FormatTarget.From(c.Single);
            return region;
        }

        // the class the rows are read into

        /// <summary>
        /// "GetRecordAsync&lt;Foo&gt;(sql)": the string is an argument of a generic call, directly or through a variable of the
        /// same method (string sql = ...; return GetRecordAsync&lt;Foo&gt;(sql);). Returns Foo.
        /// </summary>
        internal static string ResultTypeOf(SyntaxNode top)
        {
            SyntaxNode e = top;
            for (int guard = 0; guard < 16; guard++)
            {
                var p = e.Parent;
                switch (p)
                {
                    case ParenthesizedExpressionSyntax _:
                    case CheckedExpressionSyntax _:
                        e = p;
                        continue;

                    case ArgumentSyntax arg:
                        if (arg.Parent is ArgumentListSyntax al && al.Parent is InvocationExpressionSyntax inv)
                        {
                            var direct = GenericArgumentOf(inv);
                            if (direct != null) return direct;
                            if (RightmostName(inv.Expression) == "Format" && al.Arguments.IndexOf(arg) == 0) { e = inv; continue; }
                        }
                        return null;

                    case EqualsValueClauseSyntax evc when evc.Parent is VariableDeclaratorSyntax vd:
                        return ResultTypeOfVariable(vd.Identifier.ValueText, vd);

                    case AssignmentExpressionSyntax assign when assign.Right == e:
                        return ResultTypeOfVariable(NameOf(assign.Left), assign);

                    default:
                        return null;
                }
            }
            return null;
        }

        private static string ResultTypeOfVariable(string name, SyntaxNode at)
        {
            if (string.IsNullOrEmpty(name)) return null;
            SyntaxNode scope = at.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax or TypeDeclarationSyntax);
            if (scope == null) return null;
            foreach (var inv in scope.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (!inv.ArgumentList.Arguments.Any(a => a.Expression is IdentifierNameSyntax id && id.Identifier.ValueText == name)) continue;
                var type = GenericArgumentOf(inv);
                if (type != null) return type;
            }
            return null;
        }

        private static string GenericArgumentOf(InvocationExpressionSyntax inv)
        {
            var generic = inv.Expression as GenericNameSyntax ?? (inv.Expression as MemberAccessExpressionSyntax)?.Name as GenericNameSyntax;
            if (generic == null || generic.TypeArgumentList.Arguments.Count != 1) return null;
            return SimpleTypeName(generic.TypeArgumentList.Arguments[0]);
        }

        private static string SimpleTypeName(TypeSyntax t)
        {
            return t switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText == "dynamic" ? null : id.Identifier.ValueText,
                QualifiedNameSyntax q => SimpleTypeName(q.Right),
                NullableTypeSyntax n => SimpleTypeName(n.ElementType),
                ArrayTypeSyntax a => SimpleTypeName(a.ElementType),
                GenericNameSyntax g when g.TypeArgumentList.Arguments.Count == 1 => SimpleTypeName(g.TypeArgumentList.Arguments[0]),// List<Foo> -> Foo
                _ => null,// int, string, dynamic ...
            };
        }

        private static bool IsStringExpression(SyntaxNode n) =>
            n is InterpolatedStringExpressionSyntax || (n is LiteralExpressionSyntax l && l.IsKind(SyntaxKind.StringLiteralExpression));

        private static SyntaxNode ChainRoot(SyntaxNode node)
        {
            var cur = node;
            while (true)
            {
                var p = cur.Parent;
                if (p is ParenthesizedExpressionSyntax) { cur = p; continue; }
                if (p is BinaryExpressionSyntax b && b.IsKind(SyntaxKind.AddExpression)) { cur = p; continue; }
                return cur;
            }
        }

        private static void Flatten(SyntaxNode e, Collector c)
        {
            switch (e)
            {
                case ParenthesizedExpressionSyntax pe:
                    Flatten(pe.Expression, c);
                    break;
                case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.AddExpression):
                    c.Concat = true;
                    Flatten(b.Left, c);
                    Flatten(b.Right, c);
                    break;
                case LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.StringLiteralExpression):
                    c.Pieces++;
                    c.Single = lit;
                    AddLiteral(lit.Token, c);
                    break;
                case InterpolatedStringExpressionSyntax ise:
                    c.Pieces++;
                    c.Single = ise;
                    AddInterpolated(ise, c);
                    break;
                default:
                    c.Foreign++;
                    c.Parts.Add(TextPart.MakeHole(DescribeHole(e as ExpressionSyntax)));
                    break;
            }
        }

        /// <summary>Remembers what the C# expression behind a hole looks like (used by the SQL value checks).</summary>
        private static SqlHole DescribeHole(ExpressionSyntax e, SyntaxNode whole = null)
        {
            var hole = new SqlHole();
            if (e == null) return hole;

            hole.Expression = e.ToString().Trim();
            hole.BufferStart = e.SpanStart;
            hole.BufferLength = e.Span.Length;
            if (whole != null) { hole.SourceStart = whole.SpanStart; hole.SourceLength = whole.Span.Length; }

            ExpressionSyntax inner = e;
            while (inner is ParenthesizedExpressionSyntax pe) inner = pe.Expression;

            switch (inner)
            {
                case InvocationExpressionSyntax inv:
                    hole.Callee = inv.Expression.ToString().Trim();
                    hole.CalleeStart = inv.Expression.SpanStart;
                    hole.CalleeLength = inv.Expression.Span.Length;
                    hole.Shape = hole.Callee == "nameof" ? HoleShape.SafeLiteral : HoleShape.Invocation;
                    break;
                case IdentifierNameSyntax _:
                case MemberAccessExpressionSyntax _:
                case ElementAccessExpressionSyntax _:
                    hole.Shape = HoleShape.Name;
                    break;
                case LiteralExpressionSyntax _:
                    hole.Shape = HoleShape.SafeLiteral;
                    break;
                case ConditionalExpressionSyntax cond when IsLiteral(cond.WhenTrue) && IsLiteral(cond.WhenFalse):
                    hole.Shape = HoleShape.SafeLiteral;
                    break;
                case CastExpressionSyntax cast when IsIntegralType(cast.Type):      // {(int)STATUS.LAGER}
                    hole.Shape = HoleShape.SafeLiteral;
                    break;
                case InterpolatedStringExpressionSyntax _:                          // its own holes are checked as a separate region
                    hole.Shape = HoleShape.SafeLiteral;
                    break;
                case ConditionalExpressionSyntax cond:                              // {(x > 0 ? mn.sql_num(x) : "NULL")}
                    hole.Shape = HoleShape.Conditional;
                    hole.Branches.Add(DescribeHole(cond.WhenTrue));
                    hole.Branches.Add(DescribeHole(cond.WhenFalse));
                    break;
                default:
                    hole.Shape = HoleShape.Other;
                    break;
            }
            return hole;
        }

        private static bool IsLiteral(ExpressionSyntax e)
        {
            while (e is ParenthesizedExpressionSyntax pe) e = pe.Expression;
            return e is LiteralExpressionSyntax;
        }
        private static bool IsIntegralType(TypeSyntax t) =>
            t is PredefinedTypeSyntax p && p.Keyword.Kind() is SyntaxKind.IntKeyword or SyntaxKind.LongKeyword or SyntaxKind.ShortKeyword
                or SyntaxKind.ByteKeyword or SyntaxKind.SByteKeyword or SyntaxKind.UIntKeyword or SyntaxKind.ULongKeyword or SyntaxKind.UShortKeyword;

        private static void AddLiteral(SyntaxToken token, Collector c)
        {
            string t = token.Text;
            LiteralStyle style;
            int from, to;

            if (token.IsKind(SyntaxKind.SingleLineRawStringLiteralToken) || token.IsKind(SyntaxKind.MultiLineRawStringLiteralToken))
            {
                style = LiteralStyle.Raw;
                int q = 0;
                while (q < t.Length && t[q] == '"') q++;
                from = q;
                to = t.Length >= 2 * q && t.Substring(t.Length - q).All(ch => ch == '"') ? t.Length - q : t.Length;
            }
            else if (t.StartsWith("@\"", StringComparison.Ordinal))
            {
                style = LiteralStyle.Verbatim;
                from = 2;
                to = t.Length >= 3 && t[t.Length - 1] == '"' ? t.Length - 1 : t.Length;
            }
            else
            {
                style = LiteralStyle.Regular;
                from = t.StartsWith("\"", StringComparison.Ordinal) ? 1 : 0;
                to = EndsWithUnescapedQuote(t) && t.Length > from ? t.Length - 1 : t.Length;
            }

            if (to < from) to = from;
            AddPart(c, token.SpanStart + from, t.Substring(from, to - from), style, false);
        }

        private static void AddInterpolated(InterpolatedStringExpressionSyntax ise, Collector c)
        {
            string start = ise.StringStartToken.Text;
            var style = start.Contains("\"\"\"") ? LiteralStyle.Raw : start.Contains("@") ? LiteralStyle.Verbatim : LiteralStyle.Regular;

            foreach (var content in ise.Contents)
            {
                if (content is InterpolatedStringTextSyntax ts)
                    AddPart(c, ts.TextToken.SpanStart, ts.TextToken.Text, style, true);
                else if (content is InterpolationSyntax interp)
                    c.Parts.Add(TextPart.MakeHole(DescribeHole(interp.Expression, interp)));
                else
                    c.Parts.Add(TextPart.MakeHole());
            }

            // A completely empty interpolated string still needs a place for the caret to live.
            if (!ise.Contents.OfType<InterpolatedStringTextSyntax>().Any())
                AddPart(c, ise.StringStartToken.Span.End, "", style, true);
        }

        private static void AddPart(Collector c, int bufferStart, string raw, LiteralStyle style, bool interpolated)
        {
            c.HasLiteral = true;
            if (style == LiteralStyle.Raw) c.Raw++; else c.NonRaw++;
            c.Parts.Add(TextPart.Literal(bufferStart, CSharpStringNormalizer.Normalize(raw, style, interpolated)));
        }

        private static bool EndsWithUnescapedQuote(string t)
        {
            if (t.Length < 2 || t[t.Length - 1] != '"') return false;
            int backslashes = 0;
            for (int i = t.Length - 2; i >= 0 && t[i] == '\\'; i--) backslashes++;
            return backslashes % 2 == 0;
        }

        // ------------------------------------------------------------------ deciding how SQL-ish the context is

        private static DetectionTier DetectHint(SyntaxNode root, DetectionSettings s)
        {
            if (HasLanguageComment(root)) return DetectionTier.Explicit;

            SyntaxNode e = root;
            for (int guard = 0; guard < 64; guard++)
            {
                var p = e.Parent;
                if (p == null) return DetectionTier.None;

                switch (p)
                {
                    case ParenthesizedExpressionSyntax _:
                    case CheckedExpressionSyntax _:
                    case CastExpressionSyntax _:
                        e = p;
                        continue;

                    case PostfixUnaryExpressionSyntax _:
                        e = p;
                        continue;

                    case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.AddExpression) || bin.IsKind(SyntaxKind.CoalesceExpression):
                        e = p;
                        continue;

                    case ConditionalExpressionSyntax cond when cond.WhenTrue == e || cond.WhenFalse == e:
                        e = p;
                        continue;

                    case SwitchExpressionArmSyntax arm when arm.Expression == e && arm.Parent != null:
                        e = arm.Parent;
                        continue;

                    case InitializerExpressionSyntax init when init.Parent != null:
                        e = init.Parent;
                        continue;

                    case MemberAccessExpressionSyntax ma when ma.Expression == e && ma.Parent is InvocationExpressionSyntax inv
                                                              && PassThroughMethods.Contains(ma.Name.Identifier.ValueText):
                        e = inv;
                        continue;

                    case ArrowExpressionClauseSyntax arrow:
                        return FromDeclaration(arrow.Parent, s);

                    case EqualsValueClauseSyntax evc:
                        return FromDeclaration(evc.Parent, s);

                    case AssignmentExpressionSyntax assign when assign.Right == e:
                        return FromName(NameOf(assign.Left), s);

                    case ReturnStatementSyntax ret:
                        return FromDeclaration(ret.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax or PropertyDeclarationSyntax), s);

                    case ArgumentSyntax arg:
                        {
                            var result = FromArgument(arg, s, out SyntaxNode passThrough);
                            if (passThrough != null) { e = passThrough; continue; }
                            return result;
                        }

                    default:
                        return DetectionTier.None;
                }
            }
            return DetectionTier.None;
        }

        private static DetectionTier FromArgument(ArgumentSyntax arg, DetectionSettings s, out SyntaxNode passThrough)
        {
            passThrough = null;
            if (arg.Parent is not ArgumentListSyntax list) return DetectionTier.None;

            // named argument: Execute(commandText: "...")
            if (arg.NameColon != null)
            {
                var named = FromName(arg.NameColon.Name.Identifier.ValueText, s);
                if (named != DetectionTier.None) return named;
            }

            int index = list.Arguments.IndexOf(arg);
            if (index < 0) return DetectionTier.None;

            switch (list.Parent)
            {
                case InvocationExpressionSyntax inv:
                    {
                        string method = RightmostName(inv.Expression);
                        if (method == "Format" && index == 0)
                        {
                            passThrough = inv;                       // string.Format("SELECT ... {0}", x) takes its context from where the result goes
                            return DetectionTier.None;
                        }

                        if (BuilderMethods.Contains(method) && inv.Expression is MemberAccessExpressionSyntax bma)
                            return FromName(RightmostName(bma.Expression), s);

                        if (index <= 1)
                            return FromHint(s.Names.ClassifyMethod(method));
                        return DetectionTier.None;
                    }

                case ObjectCreationExpressionSyntax oc when index <= 1:
                    return NameHeuristics.IsDbCommandType(RightmostName(oc.Type)) ? DetectionTier.Explicit : DetectionTier.None;

                default:
                    return DetectionTier.None;
            }
        }

        private static DetectionTier FromDeclaration(SyntaxNode decl, DetectionSettings s)
        {
            if (decl == null) return DetectionTier.None;

            string name = null;
            SyntaxList<AttributeListSyntax> attributes = default;

            switch (decl)
            {
                case VariableDeclaratorSyntax vd:
                    name = vd.Identifier.ValueText;
                    if (vd.Parent?.Parent is FieldDeclarationSyntax fd) attributes = fd.AttributeLists;
                    break;
                case PropertyDeclarationSyntax pd:
                    name = pd.Identifier.ValueText;
                    attributes = pd.AttributeLists;
                    break;
                case ParameterSyntax ps:
                    name = ps.Identifier.ValueText;
                    attributes = ps.AttributeLists;
                    break;
                case MethodDeclarationSyntax md:
                    name = md.Identifier.ValueText;
                    attributes = md.AttributeLists;
                    break;
                case LocalFunctionStatementSyntax lf:
                    name = lf.Identifier.ValueText;
                    break;
                case AccessorDeclarationSyntax acc when acc.Parent?.Parent is PropertyDeclarationSyntax owner:
                    name = owner.Identifier.ValueText;
                    attributes = owner.AttributeLists;
                    break;
                case BaseMethodDeclarationSyntax _:
                    return DetectionTier.None;
                default:
                    return DetectionTier.None;
            }

            if (HasSqlAttribute(attributes)) return DetectionTier.Explicit;
            return FromName(name, s);
        }

        private static DetectionTier FromName(string name, DetectionSettings s) => FromHint(s.Names.Classify(name));

        private static DetectionTier FromHint(NameHint hint) =>
            hint == NameHint.Strong ? DetectionTier.Explicit : hint == NameHint.Weak ? DetectionTier.Hinted : DetectionTier.None;

        private static bool HasSqlAttribute(SyntaxList<AttributeListSyntax> lists)
        {
            foreach (var list in lists)
                foreach (var attr in list.Attributes)
                {
                    string n = RightmostName(attr.Name);
                    if (n is not "StringSyntax" and not "StringSyntaxAttribute" and not "Language" and not "LanguageAttribute") continue;
                    var firstArg = attr.ArgumentList?.Arguments.FirstOrDefault();
                    if (firstArg?.Expression is LiteralExpressionSyntax lit &&
                        lit.Token.ValueText.IndexOf("sql", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            return false;
        }

        /// <summary>`// language=sql` (or /* language=sql */) on the string, its statement or its member.</summary>
        private static bool HasLanguageComment(SyntaxNode node)
        {
            // "= /* language=sql */ "..."" : a comment on the same line belongs to the *previous* token as trailing trivia.
            var before = node.GetFirstToken().GetPreviousToken();
            if (!before.IsKind(SyntaxKind.None))
            {
                foreach (var trivia in before.TrailingTrivia)
                {
                    if ((trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)) &&
                        LanguageComment.IsMatch(trivia.ToString()))
                    {
                        return true;
                    }
                }
            }

            for (var n = node; n != null; n = n.Parent)
            {
                foreach (var trivia in n.GetLeadingTrivia())
                {
                    if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) && !trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)) continue;
                    if (LanguageComment.IsMatch(trivia.ToString())) return true;
                }
                if (n is StatementSyntax or MemberDeclarationSyntax) break;
            }
            return false;
        }

        // ------------------------------------------------------------------ small helpers

        private static string NameOf(ExpressionSyntax e)
        {
            return e switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
                MemberBindingExpressionSyntax mb => mb.Name.Identifier.ValueText,
                ElementAccessExpressionSyntax ea => NameOf(ea.Expression),
                _ => null,
            };
        }

        private static string RightmostName(SyntaxNode e)
        {
            return e switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                GenericNameSyntax g => g.Identifier.ValueText,
                MemberAccessExpressionSyntax ma => RightmostName(ma.Name),
                MemberBindingExpressionSyntax mb => RightmostName(mb.Name),
                QualifiedNameSyntax q => RightmostName(q.Right),
                AliasQualifiedNameSyntax aq => RightmostName(aq.Name),
                ElementAccessExpressionSyntax ea => RightmostName(ea.Expression),
                InvocationExpressionSyntax inv => RightmostName(inv.Expression),
                ConditionalAccessExpressionSyntax ca => RightmostName(ca.WhenNotNull),
                _ => null,
            };
        }
    }
}
