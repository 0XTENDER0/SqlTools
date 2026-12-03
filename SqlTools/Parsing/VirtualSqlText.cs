using System;
using System.Collections.Generic;
using System.Text;

namespace SqlTools.Parsing
{
    internal enum LiteralStyle { Regular, Verbatim, Raw }

    /// <summary>
    /// Rewrites the raw source text of a C# string literal into SQL-ish text of exactly the same length, so any
    /// offset in the result maps 1:1 to the editor buffer. Escapes that matter to SQL are kept (\" becomes "" so the
    /// lexer sees a quoted identifier), everything else turns into whitespace.
    /// </summary>
    internal static class CSharpStringNormalizer
    {
        public static string Normalize(string raw, LiteralStyle style, bool interpolated)
        {
            if (style == LiteralStyle.Raw) return raw;

            var sb = new StringBuilder(raw.Length);
            int i = 0;
            while (i < raw.Length)
            {
                char c = raw[i];

                if (interpolated && (c == '{' || c == '}') && i + 1 < raw.Length && raw[i + 1] == c)
                {
                    sb.Append("  ");
                    i += 2;
                    continue;
                }

                if (style == LiteralStyle.Regular && c == '\\')
                {
                    if (i + 1 >= raw.Length) { sb.Append(' '); i++; continue; }
                    char e = raw[i + 1];
                    int len = 2;
                    string replacement;
                    switch (e)
                    {
                        case '"': replacement = "\"\""; break;
                        case '\'': replacement = "' "; break;
                        case 'n': replacement = "\n "; break;
                        case 'r': replacement = "\r "; break;
                        case 'u': len = Math.Min(6, raw.Length - i); replacement = null; break;
                        case 'U': len = Math.Min(10, raw.Length - i); replacement = null; break;
                        case 'x':
                            len = 2;
                            while (len < 6 && i + len < raw.Length && Uri.IsHexDigit(raw[i + len])) len++;
                            replacement = null;
                            break;
                        default: replacement = null; break;
                    }
                    sb.Append(replacement ?? new string(' ', len));
                    i += len;
                    continue;
                }

                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }
    }

    internal readonly struct SqlSegment
    {
        public SqlSegment(int virtualStart, int bufferStart, int length) { VirtualStart = virtualStart; BufferStart = bufferStart; Length = length; }
        public int VirtualStart { get; }
        public int BufferStart { get; }
        public int Length { get; }
        public int VirtualEnd => VirtualStart + Length;
        public int BufferEnd => BufferStart + Length;
    }

    internal enum HoleShape
    {
        /// <summary>Anything we can't say much about (a ternary with variables, arithmetic...).</summary>
        Other,
        /// <summary>A method call: mn.sql_str(x), string.Join(...).</summary>
        Invocation,
        /// <summary>A plain name or member chain: id, Globals.databasename, item.Name.</summary>
        Name,
        /// <summary>A number, a string literal, nameof(...), or a ternary of literals: cannot carry user input.</summary>
        SafeLiteral,
        Conditional
    }

    /// <summary>
    /// One interpolation / non-literal operand of a string. Remembers the C# expression so the SQL checks can talk
    /// about it ("mn.sql_str produces text but the column is int") and so quick fixes can rewrite it.
    /// </summary>
    internal sealed class SqlHole
    {
        /// <summary>Offset of the placeholder character in <see cref="VirtualSqlText.Text"/> (set when the text is built).</summary>
        public int Offset;
        public string Expression = "";
        public int BufferStart = -1;
        public int BufferLength;
        public HoleShape Shape = HoleShape.Other;
        public List<SqlHole> Branches = new List<SqlHole>();
        /// <summary>For an Invocation: the called thing, e.g. "mn.sql_str".</summary>
        public string Callee;
        public int CalleeStart = -1;
        public int CalleeLength;
        /// <summary>How many directly adjacent holes were merged into this one placeholder (checks skip merged holes).</summary>
        public int Count = 1;
        /// <summary>The whole interpolation as written, braces included ("{mn.sql_num(id)}"). -1 for concatenation operands.</summary>
        public int SourceStart = -1;
        public int SourceLength;
    }

    internal readonly struct TextPart
    {
        private TextPart(bool isHole, int bufferStart, string text, SqlHole hole) { IsHole = isHole; BufferStart = bufferStart; Text = text; Hole = hole; }
        public static TextPart Literal(int bufferStart, string normalizedText) => new TextPart(false, bufferStart, normalizedText, null);
        public static TextPart MakeHole() => new TextPart(true, -1, null, null);
        public static TextPart MakeHole(SqlHole info) => new TextPart(true, -1, null, info);
        public bool IsHole { get; }
        public int BufferStart { get; }
        public string Text { get; }
        public SqlHole Hole { get; }
    }

    /// <summary>
    /// The concatenation of one or more string literal contents, with <see cref="SqlLexer.Hole"/> standing in for
    /// interpolations and non-literal operands, plus the mapping back to editor positions.
    /// </summary>
    internal sealed class VirtualSqlText
    {
        private VirtualSqlText(string text, SqlSegment[] segments, bool rawQuotes, SqlHole[] holes)
        {
            Text = text;
            Segments = segments;
            RawQuotes = rawQuotes;
            Holes = holes;
        }

        public string Text { get; }
        public SqlSegment[] Segments { get; }
        public bool RawQuotes { get; }
        /// <summary>One entry per placeholder character in <see cref="Text"/>, in order.</summary>
        public SqlHole[] Holes { get; }
        public static VirtualSqlText Build(IEnumerable<TextPart> parts, bool rawQuotes)
        {
            var sb = new StringBuilder();
            var segments = new List<SqlSegment>();
            var holes = new List<SqlHole>();
            bool lastWasHole = false;
            foreach (var part in parts)
            {
                if (part.IsHole)
                {
                    if (!lastWasHole)
                    {
                        var info = part.Hole ?? new SqlHole();
                        info.Offset = sb.Length;
                        holes.Add(info);
                        sb.Append(SqlLexer.Hole);
                    }
                    else if (holes.Count > 0)
                        holes[holes.Count - 1].Count++;       // {a}{b}: one placeholder, flagged so checks stay quiet
                    lastWasHole = true;
                    continue;
                }
                lastWasHole = false;
                segments.Add(new SqlSegment(sb.Length, part.BufferStart, part.Text.Length));
                sb.Append(part.Text);
            }
            return new VirtualSqlText(sb.ToString(), segments.ToArray(), rawQuotes, holes.ToArray());
        }

        /// <summary>Maps an editor position to an offset in <see cref="Text"/>. The end of a segment counts as inside.</summary>
        public bool TryGetVirtualOffset(int bufferPosition, out int offset)
        {
            foreach (var s in Segments)
            {
                if (bufferPosition >= s.BufferStart && bufferPosition <= s.BufferEnd)
                {
                    offset = s.VirtualStart + (bufferPosition - s.BufferStart);
                    return true;
                }
            }
            offset = -1;
            return false;
        }

        /// <summary>Maps a virtual range to editor ranges (a range spanning a hole is split in two).</summary>
        public IEnumerable<KeyValuePair<int, int>> MapToBuffer(int virtualStart, int length)
        {
            int end = virtualStart + length;
            foreach (var s in Segments)
            {
                int from = Math.Max(virtualStart, s.VirtualStart);
                int to = Math.Min(end, s.VirtualEnd);
                if (to > from)
                    yield return new KeyValuePair<int, int>(s.BufferStart + (from - s.VirtualStart), to - from);
            }
        }

        public bool TryGetBufferRange(int virtualStart, int length, out int bufferStart, out int bufferLength)
        {
            foreach (var r in MapToBuffer(virtualStart, length))
            {
                bufferStart = r.Key;
                bufferLength = r.Value;
                return true;
            }
            // Empty range at a segment boundary.
            if (length == 0 && TryGetBufferPosition(virtualStart, out bufferStart))
            {
                bufferLength = 0;
                return true;
            }
            bufferStart = bufferLength = 0;
            return false;
        }

        public bool TryGetBufferPosition(int virtualOffset, out int bufferPosition)
        {
            foreach (var s in Segments)
            {
                if (virtualOffset >= s.VirtualStart && virtualOffset <= s.VirtualEnd)
                {
                    bufferPosition = s.BufferStart + (virtualOffset - s.VirtualStart);
                    return true;
                }
            }
            bufferPosition = -1;
            return false;
        }
    }
}
