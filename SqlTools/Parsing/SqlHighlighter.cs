using System;
using System.Collections.Generic;

namespace SqlTools.Parsing
{
    internal enum SqlClass { Keyword, Operator, Function, Variable, Literal, StringLiteral, Comment, Defined, DataType }

    internal readonly struct ClassifiedRange
    {
        public ClassifiedRange(int start, int length, SqlClass cls) { Start = start; Length = length; Class = cls; }
        public int Start { get; }
        public int Length { get; }
        public SqlClass Class { get; }
    }

    internal static class SqlHighlighter
    {
        // Words after which "name(" is a declaration/table reference, not a function call.
        private static readonly HashSet<string> NameIntroducers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "into", "from", "join", "update", "table", "view", "proc", "procedure", "function", "trigger", "index", "on", "as", "type", "sequence", "synonym", "constraint", "exists"
        };

        /// <param name="tokens">Full token list (including comments) as produced by <see cref="SqlLexer"/>.</param>
        public static List<ClassifiedRange> Highlight(string text, List<SqlToken> tokens)
        {
            var result = new List<ClassifiedRange>(tokens.Count);

            // Index of the previous / next non-comment token for each position.
            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                switch (t.Kind)
                {
                    case TokenKind.Comment:
                        result.Add(new ClassifiedRange(t.Start, t.Length, SqlClass.Comment));
                        break;

                    case TokenKind.String:
                        result.Add(new ClassifiedRange(t.Start, t.Length, SqlClass.StringLiteral));
                        break;

                    case TokenKind.Number:
                        result.Add(new ClassifiedRange(t.Start, t.Length, SqlClass.Literal));
                        break;

                    case TokenKind.Variable:
                        result.Add(new ClassifiedRange(t.Start, t.Length, t.Length > 1 && text[t.Start] == '@' && text[t.Start + 1] == '@' ? SqlClass.Function : SqlClass.Variable));
                        break;

                    case TokenKind.QuotedIdentifier:
                        // Brackets get the operator colour (as before); the identifier itself keeps the string colour.
                        if (text[t.Start] == '[')
                        {
                            result.Add(new ClassifiedRange(t.Start, 1, SqlClass.Operator));
                            if (t.Length > 1 && text[t.End - 1] == ']')
                                result.Add(new ClassifiedRange(t.End - 1, 1, SqlClass.Operator));
                        }
                        break;

                    case TokenKind.Operator:
                        result.Add(new ClassifiedRange(t.Start, 1, SqlClass.Operator));
                        break;

                    case TokenKind.Word:
                        ClassifyWord(text, tokens, i, result);
                        break;
                }
            }
            return result;
        }

        private static void ClassifyWord(string text, List<SqlToken> tokens, int i, List<ClassifiedRange> result)
        {
            var t = tokens[i];
            string word = text.Substring(t.Start, t.Length);
            int prev = PrevSignificant(tokens, i);
            int next = NextSignificant(tokens, i);

            bool afterDot = prev >= 0 && tokens[prev].IsOp(text, '.');
            bool beforeParen = next >= 0 && tokens[next].IsOp(text, '(');

            // member access: u.Date, dbo.fn_Something(
            if (afterDot)
            {
                if (beforeParen) result.Add(new ClassifiedRange(t.Start, t.Length, SqlClass.Defined));
                return;
            }

            if (word.Length > 0 && (word[0] == '#')) return; // temp table names

            if (beforeParen && SqlVocabulary.Functions.Contains(word))
            {
                result.Add(new ClassifiedRange(t.Start, t.Length, SqlClass.Function));
                return;
            }

            if (SqlVocabulary.Operators.Contains(word))
            {
                result.Add(new ClassifiedRange(t.Start, t.Length, SqlClass.Operator));
                return;
            }

            if (SqlVocabulary.DataTypes.Contains(word))
            {
                result.Add(new ClassifiedRange(t.Start, t.Length, SqlClass.DataType));
                return;
            }

            if (SqlVocabulary.Keywords.Contains(word))
            {
                result.Add(new ClassifiedRange(t.Start, t.Length, SqlClass.Keyword));
                return;
            }

            // Unknown name directly followed by "(" is a user function call, unless it is a declaration/table name.
            if (beforeParen)
            {
                bool declaration = prev >= 0 && tokens[prev].Kind == TokenKind.Word &&
                                   NameIntroducers.Contains(text.Substring(tokens[prev].Start, tokens[prev].Length));
                if (!declaration)
                    result.Add(new ClassifiedRange(t.Start, t.Length, SqlClass.Function));
            }
        }

        internal static int PrevSignificant(List<SqlToken> tokens, int i)
        {
            for (int k = i - 1; k >= 0; k--) if (tokens[k].Kind != TokenKind.Comment) return k;
            return -1;
        }

        internal static int NextSignificant(List<SqlToken> tokens, int i)
        {
            for (int k = i + 1; k < tokens.Count; k++) if (tokens[k].Kind != TokenKind.Comment) return k;
            return -1;
        }
    }
}
