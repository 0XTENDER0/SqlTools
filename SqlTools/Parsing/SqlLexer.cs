using System;
using System.Collections.Generic;

namespace SqlTools.Parsing
{
    internal enum TokenKind { Word, Number, String, QuotedIdentifier, Variable, Operator, Comment, Placeholder }

    internal readonly struct SqlToken
    {
        public SqlToken(int start, int length, TokenKind kind) { Start = start; Length = length; Kind = kind; }
        public int Start { get; }
        public int Length { get; }
        public TokenKind Kind { get; }
        public int End => Start + Length;
        public string Text(string source) => source.Substring(Start, Length);
        public bool IsOp(string source, char c) => Kind == TokenKind.Operator && Length == 1 && source[Start] == c;
        public bool IsWord(string source, string word) =>
            Kind == TokenKind.Word && Length == word.Length && string.Compare(source, Start, word, 0, Length, StringComparison.OrdinalIgnoreCase) == 0;
    }

    /// <summary>
    /// Small, forgiving SQL tokenizer. It works on "virtual text": the contents of one or more C# string
    /// literals with C# escapes already neutralised (see CSharpStringNormalizer), where <see cref="Hole"/>
    /// marks a gap (interpolation or a concatenated expression). It never throws and never loops forever,
    /// which matters because it runs on half-typed code.
    /// </summary>
    internal static class SqlLexer
    {
        public const char Hole = '\u0001';

        public static List<SqlToken> Tokenize(string text, bool rawQuotes)
        {
            var tokens = new List<SqlToken>();
            int n = text.Length;
            int i = 0;

            while (i < n)
            {
                char c = text[i];
                int start = i;

                if (c == Hole) { tokens.Add(new SqlToken(i, 1, TokenKind.Placeholder)); i++; continue; }
                if (char.IsWhiteSpace(c)) { i++; continue; }

                // -- line comment
                if (c == '-' && i + 1 < n && text[i + 1] == '-')
                {
                    i += 2;
                    while (i < n && text[i] != '\n' && text[i] != '\r' && text[i] != Hole) i++;
                    tokens.Add(new SqlToken(start, i - start, TokenKind.Comment));
                    continue;
                }

                // /* block comment */  (unterminated runs to the end: exactly what you want while typing)
                if (c == '/' && i + 1 < n && text[i + 1] == '*')
                {
                    int close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = close < 0 ? n : close + 2;
                    tokens.Add(new SqlToken(start, i - start, TokenKind.Comment));
                    continue;
                }

                // 'string' and N'string'
                if (c == '\'' || ((c == 'N' || c == 'n') && i + 1 < n && text[i + 1] == '\''))
                {
                    if (c != '\'') i++;
                    i = SkipString(text, i);
                    tokens.Add(new SqlToken(start, i - start, TokenKind.String));
                    continue;
                }

                // "quoted identifier" (C# escapes the quote as \" or "" depending on literal style)
                int q = QuoteLength(text, i, rawQuotes);
                if (q > 0)
                {
                    i += q;
                    while (i < n)
                    {
                        int q2 = QuoteLength(text, i, rawQuotes);
                        if (q2 > 0) { i += q2; break; }
                        if (text[i] == '\n' || text[i] == '\r') break;
                        i++;
                    }
                    tokens.Add(new SqlToken(start, i - start, TokenKind.QuotedIdentifier));
                    continue;
                }

                // [bracketed] identifier
                if (c == '[')
                {
                    i++;
                    while (i < n && text[i] != '\n' && text[i] != '\r')
                    {
                        if (text[i] == ']')
                        {
                            if (i + 1 < n && text[i + 1] == ']') { i += 2; continue; }
                            i++;
                            break;
                        }
                        i++;
                    }
                    tokens.Add(new SqlToken(start, i - start, TokenKind.QuotedIdentifier));
                    continue;
                }

                // `backtick` identifier (MySQL)
                if (c == '`')
                {
                    i++;
                    while (i < n && text[i] != '\n' && text[i] != '`') i++;
                    if (i < n && text[i] == '`') i++;
                    tokens.Add(new SqlToken(start, i - start, TokenKind.QuotedIdentifier));
                    continue;
                }

                // @variable, @@global
                if (c == '@')
                {
                    int j = i + 1;
                    if (j < n && text[j] == '@') j++;
                    int k = j;
                    while (k < n && IsWordChar(text[k])) k++;
                    if (k > j)
                    {
                        tokens.Add(new SqlToken(start, k - start, TokenKind.Variable));
                        i = k;
                        continue;
                    }
                }

                // :named parameter (but not ::cast)
                if (c == ':' && i + 1 < n && (char.IsLetter(text[i + 1]) || text[i + 1] == '_')
                    && (i == 0 || " \t\r\n(,=<>+-*/".IndexOf(text[i - 1]) >= 0))
                {
                    int k = i + 1;
                    while (k < n && IsWordChar(text[k])) k++;
                    tokens.Add(new SqlToken(start, k - start, TokenKind.Variable));
                    i = k;
                    continue;
                }

                // $1 positional parameter, ? parameter
                if (c == '$' && i + 1 < n && char.IsDigit(text[i + 1]))
                {
                    int k = i + 1;
                    while (k < n && char.IsDigit(text[k])) k++;
                    tokens.Add(new SqlToken(start, k - start, TokenKind.Variable));
                    i = k;
                    continue;
                }
                if (c == '?')
                {
                    tokens.Add(new SqlToken(i, 1, TokenKind.Variable));
                    i++;
                    continue;
                }

                // numbers
                if (char.IsDigit(c))
                {
                    if (c == '0' && i + 1 < n && (text[i + 1] == 'x' || text[i + 1] == 'X'))
                    {
                        i += 2;
                        while (i < n && Uri.IsHexDigit(text[i])) i++;
                    }
                    else
                    {
                        while (i < n && char.IsDigit(text[i])) i++;
                        if (i + 1 < n && text[i] == '.' && char.IsDigit(text[i + 1]))
                        {
                            i++;
                            while (i < n && char.IsDigit(text[i])) i++;
                        }
                        if (i < n && (text[i] == 'e' || text[i] == 'E'))
                        {
                            int j = i + 1;
                            if (j < n && (text[j] == '+' || text[j] == '-')) j++;
                            if (j < n && char.IsDigit(text[j]))
                            {
                                i = j;
                                while (i < n && char.IsDigit(text[i])) i++;
                            }
                        }
                    }
                    // 1abc is an identifier-ish thing (e.g. 3rdParty); don't colour half of it as a number.
                    if (i < n && (char.IsLetter(text[i]) || text[i] == '_'))
                    {
                        while (i < n && IsWordChar(text[i])) i++;
                        tokens.Add(new SqlToken(start, i - start, TokenKind.Word));
                    }
                    else
                    {
                        tokens.Add(new SqlToken(start, i - start, TokenKind.Number));
                    }
                    continue;
                }

                // words (keywords / identifiers / #temp tables)
                if (char.IsLetter(c) || c == '_' ||
                    (c == '#' && i + 1 < n && (char.IsLetter(text[i + 1]) || text[i + 1] == '_' || text[i + 1] == '#')))
                {
                    i++;
                    while (i < n && IsWordChar(text[i])) i++;
                    tokens.Add(new SqlToken(start, i - start, TokenKind.Word));
                    continue;
                }

                // {0} / {name} leftovers from string.Format style templates
                if (c == '{' && i + 1 < n)
                {
                    int close = text.IndexOf('}', i + 1, Math.Min(40, n - i - 1));
                    if (close > 0 && IsPlaceholderBody(text, i + 1, close))
                    {
                        tokens.Add(new SqlToken(start, close + 1 - start, TokenKind.Placeholder));
                        i = close + 1;
                        continue;
                    }
                }

                tokens.Add(new SqlToken(i, 1, TokenKind.Operator));
                i++;
            }

            return tokens;
        }

        private static int SkipString(string text, int i)
        {
            int n = text.Length;
            i++; // opening quote
            while (i < n)
            {
                if (text[i] == '\'')
                {
                    if (i + 1 < n && text[i + 1] == '\'') { i += 2; continue; }
                    return i + 1;
                }
                i++;
            }
            return n;
        }

        private static int QuoteLength(string text, int i, bool rawQuotes)
        {
            if (text[i] != '"') return 0;
            if (rawQuotes) return 1;
            return i + 1 < text.Length && text[i + 1] == '"' ? 2 : 0;
        }

        internal static bool IsWordChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_' || ch == '$' || ch == '#';

        private static bool IsPlaceholderBody(string text, int from, int to)
        {
            for (int k = from; k < to; k++)
            {
                char ch = text[k];
                if (!(char.IsLetterOrDigit(ch) || ch == '_' || ch == '.' || ch == ',' || ch == ':' || ch == ' ')) return false;
            }
            return true;
        }
    }
}
