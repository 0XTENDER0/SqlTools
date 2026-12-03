using SqlTools.Parsing;
using System.Collections.Generic;
using System.Linq;

namespace SqlTools.Detection
{
    internal enum DetectionTier
    {
        /// <summary>A string that nothing says is SQL.</summary>
        None,
        /// <summary>No hint, but the text itself is clearly a SQL statement.</summary>
        Content,
        /// <summary>The target name/API is SQL-ish but ambiguous ("query", "Execute"); needs SQL-looking text.</summary>
        Hinted,
        /// <summary>Unambiguous: sql-named target, DbCommand constructor, FromSqlRaw, // language=sql, [StringSyntax("sql")].</summary>
        Explicit
    }

    internal enum DetectionSensitivity
    {
        /// <summary>Only strings with a hint (variable name, API, comment, attribute).</summary>
        Strict,
        /// <summary>Hints, plus strings that are clearly complete SQL statements. Default.</summary>
        Smart,
        /// <summary>Also any string containing two or more SQL clause words (closest to the old behaviour).</summary>
        Loose
    }

    internal readonly struct BufferRange
    {
        public BufferRange(int start, int length, SqlClass cls) { Start = start; Length = length; Class = cls; }
        public int Start { get; }
        public int Length { get; }
        public SqlClass Class { get; }
        public int End => Start + Length;
    }

    internal sealed class SqlRegion
    {
        private readonly object _gate = new object();
        private List<BufferRange> _highlights;

        private SqlRegion(VirtualSqlText text, List<SqlToken> tokens, DetectionTier tier, bool isSql)
        {
            Text = text;
            Tokens = tokens;
            Tier = tier;
            IsSql = isSql;
            BufferStart = text.Segments.Length == 0 ? 0 : text.Segments.Min(s => s.BufferStart);
            BufferEnd = text.Segments.Length == 0 ? 0 : text.Segments.Max(s => s.BufferEnd);
        }

        public VirtualSqlText Text { get; }
        public List<SqlToken> Tokens { get; }
        public DetectionTier Tier { get; }
        /// <summary>True when this region should be coloured and may offer completion without being asked.</summary>
        public bool IsSql { get; }
        public int BufferStart { get; }
        public int BufferEnd { get; }
        /// <summary>
        /// Simple name of the class the rows are read into when the string ends up in a call like
        /// GetRecordAsync&lt;dc_clFoo&gt;(sql) or db.Query&lt;Foo&gt;("..."); null when unknown.
        /// </summary>
        public string ResultType { get; set; }
        /// <summary>Where the SQL text sits when the string can be re-formatted (see <see cref="FormatTarget"/>), else null.</summary>
        public FormatTarget Format { get; set; }

        // Re-scanning a file after an edit re-creates every region. Almost all strings are unchanged, so the
        // expensive part (tokenising + heuristics) is memoised by content.
        private sealed class Analysis
        {
            public List<SqlToken> Tokens;
            public DetectionTier Tier;
            public bool IsSql;
        }

        private static readonly Dictionary<string, Analysis> Memo = new Dictionary<string, Analysis>();
        private const int MemoLimit = 20000;

        public static SqlRegion Create(VirtualSqlText text, DetectionTier hint, DetectionSensitivity sensitivity)
        {
            string key = ((int)hint).ToString() + (int)sensitivity + (text.RawQuotes ? "R" : "N") + text.Text;
            Analysis a;
            lock (Memo)
                Memo.TryGetValue(key, out a);

            if (a == null)
            {
                a = Analyze(text, hint, sensitivity);
                lock (Memo)
                {
                    if (Memo.Count >= MemoLimit) Memo.Clear();
                    Memo[key] = a;
                }
            }
            return new SqlRegion(text, a.Tokens, a.Tier, a.IsSql);
        }

        private static Analysis Analyze(VirtualSqlText text, DetectionTier hint, DetectionSensitivity sensitivity)
        {
            var tokens = SqlLexer.Tokenize(text.Text, text.RawQuotes);
            var tier = hint;
            bool isSql;

            switch (hint)
            {
                case DetectionTier.Explicit:
                    isSql = true;
                    break;
                case DetectionTier.Hinted:
                    isSql = ContentHeuristics.StartsLikeStatement(text.Text, tokens) || ContentHeuristics.EvidenceScore(text.Text, tokens) >= 1;
                    break;
                default:
                    isSql = false;
                    if (sensitivity != DetectionSensitivity.Strict && text.Text.Length >= 8 && LooksPlausible(text.Text))
                    {
                        if (ContentHeuristics.LooksLikeCompleteSql(text.Text, tokens)) isSql = true;
                        else if (sensitivity == DetectionSensitivity.Loose && ContentHeuristics.EvidenceScore(text.Text, tokens) >= 2) isSql = true;
                        if (isSql) tier = DetectionTier.Content;
                    }
                    break;
            }
            return new Analysis { Tokens = tokens, Tier = tier, IsSql = isSql };
        }

        // cheap pre-filter so we don't run the heuristics on every URL / message / path in the file
        private static bool LooksPlausible(string s)
        {
            int i = 0;
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            bool startsOk = i < s.Length && (char.IsLetter(s[i]) || s[i] == ';' || s[i] == '(' || s[i] == '-' || s[i] == '/');
            return startsOk && (s.IndexOf(' ') >= 0 || s.IndexOf('\n') >= 0);
        }

        public bool TryGetVirtualOffset(int bufferPosition, out int offset) => Text.TryGetVirtualOffset(bufferPosition, out offset);

        /// <summary>Colour ranges in editor coordinates. Computed on first use.</summary>
        public List<BufferRange> GetHighlights()
        {
            lock (_gate)
            {
                if (_highlights != null) return _highlights;
                var list = new List<BufferRange>();
                foreach (var r in SqlHighlighter.Highlight(Text.Text, Tokens))
                    foreach (var mapped in Text.MapToBuffer(r.Start, r.Length))
                        list.Add(new BufferRange(mapped.Key, mapped.Value, r.Class));
                _highlights = list;
                return list;
            }
        }
    }

    /// <summary>All string regions of one snapshot.</summary>
    internal sealed class SqlRegions
    {
        public static readonly SqlRegions Empty = new SqlRegions(new List<SqlRegion>());

        public SqlRegions(List<SqlRegion> all)
        {
            All = all.OrderBy(r => r.BufferStart).ToList();
            Active = All.Where(r => r.IsSql).ToList();
        }

        public List<SqlRegion> All { get; }
        public List<SqlRegion> Active { get; }

        /// <summary>The region whose text contains the position (end of content counts as inside), or null.</summary>
        public SqlRegion FindAt(int bufferPosition, out int virtualOffset)
        {
            SqlRegion best = null;
            int bestOffset = -1;
            foreach (var r in All)
            {
                if (r.BufferStart > bufferPosition) break;
                if (r.BufferEnd < bufferPosition) continue;
                if (r.TryGetVirtualOffset(bufferPosition, out var off))
                {
                    // nested regions (a literal inside a hole of a bigger one): prefer the later-starting, i.e. innermost
                    if (best == null || r.BufferStart >= best.BufferStart) { best = r; bestOffset = off; }
                }
            }
            virtualOffset = bestOffset;
            return best;
        }

        public IEnumerable<SqlRegion> ActiveIntersecting(int start, int end)
        {
            foreach (var r in Active)
            {
                if (r.BufferStart > end) break;
                if (r.BufferEnd >= start) yield return r;
            }
        }
    }
}
