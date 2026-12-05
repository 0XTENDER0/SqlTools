using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using SqlTools.Parsing;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SqlTools.Detection
{
    /// <summary>Every SQL string found in the .cs files of a folder, with the tables and columns each one uses.</summary>
    internal sealed class UsageSnapshot
    {
        public string Root;
        public int SettingsKey;
        public List<SqlStringEntry> Entries = new List<SqlStringEntry>();
        public int FilesScanned;
        public int FilesParsed;           // the rest came from the previous snapshot
        public int FilesFailed;
        public bool Truncated;
        public TimeSpan Took;
        public DateTime BuiltUtc;

        internal sealed class FileInfoEntry
        {
            public DateTime WriteUtc;
            public long Length;
            public List<SqlStringEntry> Entries;
        }
        internal Dictionary<string, FileInfoEntry> Files = new Dictionary<string, FileInfoEntry>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Finds all SQL strings of a solution folder (same detection as in the editor) and keeps what each one uses, so
    /// "where is this column used?" and the schema drift report need no further parsing. Reads the files from disk
    /// (syntax only, no Visual Studio workspace). A rebuild only re-reads files whose time stamp or size changed.
    /// </summary>
    internal static class SqlUsageIndex
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, UsageSnapshot> Last = new Dictionary<string, UsageSnapshot>(StringComparer.OrdinalIgnoreCase);
        private static readonly SemaphoreSlim OneBuildAtATime = new SemaphoreSlim(1, 1);

        /// <summary>The up-to-date snapshot of a folder (builds or refreshes it; blocks, so call it from a background thread).</summary>
        public static UsageSnapshot GetSnapshot(string root, DetectionSettings settings, IReadOnlyDictionary<string, string> databaseAliases,
                                                int settingsKey, CancellationToken cancellation, Action<int> progress = null)
        {
            OneBuildAtATime.Wait(cancellation);
            try
            {
                UsageSnapshot previous;
                lock (Gate) Last.TryGetValue(root, out previous);
                if (previous != null && previous.SettingsKey != settingsKey) previous = null;     // other detection options: everything may differ

                var snapshot = Build(root, settings, databaseAliases, settingsKey, previous, cancellation, progress);
                lock (Gate) Last[root] = snapshot;
                return snapshot;
            }
            finally { OneBuildAtATime.Release(); }
        }

        public static void Forget()
        {
            lock (Gate) Last.Clear();
        }

        public static UsageSnapshot Build(string root, DetectionSettings settings, IReadOnlyDictionary<string, string> databaseAliases,
                                          int settingsKey, UsageSnapshot previous, CancellationToken cancellation, Action<int> progress = null)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var files = ResultClassIndex.EnumerateSources(root).Take(ResultClassIndex.MaxFiles + 1).ToList();
            bool truncated = files.Count > ResultClassIndex.MaxFiles;
            if (truncated) files.RemoveAt(files.Count - 1);

            var infos = new UsageSnapshot.FileInfoEntry[files.Count];
            int parsed = 0, failed = 0, done = 0;

            var options = new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
            Parallel.For(0, files.Count, options, i =>
            {
                string file = files[i];
                DateTime write; long length;
                try { var fi = new FileInfo(file); write = fi.LastWriteTimeUtc; length = fi.Length; }
                catch (Exception) { Interlocked.Increment(ref failed); return; }

                UsageSnapshot.FileInfoEntry old = null;
                if (previous != null) previous.Files.TryGetValue(file, out old);
                if (old != null && old.WriteUtc == write && old.Length == length)
                {
                    infos[i] = old;                 // unchanged: no read, no parse
                }
                else
                {
                    try
                    {
                        infos[i] = new UsageSnapshot.FileInfoEntry { WriteUtc = write, Length = length, Entries = ReadFile(file, settings, databaseAliases) };
                        Interlocked.Increment(ref parsed);
                    }
                    catch (Exception) { Interlocked.Increment(ref failed); }
                }

                int n = Interlocked.Increment(ref done);
                if (progress != null && n % 500 == 0) progress(n);
            });

            var snapshot = new UsageSnapshot
            {
                Root = root, SettingsKey = settingsKey, FilesScanned = files.Count, FilesParsed = parsed, FilesFailed = failed,
                Truncated = truncated, BuiltUtc = DateTime.UtcNow
            };
            for (int i = 0; i < files.Count; i++)
            {
                if (infos[i] == null) continue;
                snapshot.Files[files[i]] = infos[i];
                snapshot.Entries.AddRange(infos[i].Entries);
            }
            snapshot.Took = clock.Elapsed;
            return snapshot;
        }

        /// <summary>The SQL strings of one file. Same rules as the squiggles: only regions that count as SQL, and no keyword soup.</summary>
        internal static List<SqlStringEntry> ReadFile(string file, DetectionSettings settings, IReadOnlyDictionary<string, string> databaseAliases)
        {
            var entries = new List<SqlStringEntry>();
            string content = File.ReadAllText(file);
            var text = SourceText.From(content);
            var tree = CSharpSyntaxTree.ParseText(text);

            foreach (var region in SqlRegionFinder.Find(tree.GetRoot(), settings))
            {
                if (!region.IsSql) continue;
                if (region.Tier == DetectionTier.Content && !ContentHeuristics.StartsLikeStatement(region.Text.Text, region.Tokens)) continue;

                var model = SqlModelBuilder.Build(region.Text.Text, region.Tokens, region.Text.RawQuotes, region.Text.Holes, databaseAliases);
                var usage = SqlUsageExtractor.Extract(model);
                if (usage.IsEmpty) continue;

                FilePos At(int bufferPosition)
                {
                    var p = text.Lines.GetLinePosition(Math.Max(0, Math.Min(bufferPosition, text.Length)));
                    return new FilePos(p.Line + 1, p.Character + 1);
                }
                FilePos Locate(int virtualStart, int virtualLength)
                {
                    if (region.Text.TryGetBufferRange(virtualStart, Math.Max(1, virtualLength), out int s, out _)) return At(s);
                    return At(region.BufferStart);
                }

                var start = At(region.BufferStart);
                entries.Add(new SqlStringEntry
                {
                    File = file,
                    Line = start.Line,
                    Col = start.Col,
                    Preview = UsageReport.Preview(region.Text.Text),
                    ResultType = region.ResultType,
                    Tables = usage.Tables.ToArray(),
                    TablePos = usage.Tables.Select(t => Locate(t.Start, t.Length)).ToArray(),
                    Columns = usage.Columns.ToArray(),
                    ColumnPos = usage.Columns.Select(c => Locate(c.Start, c.Length)).ToArray()
                });
            }
            return entries;
        }
    }
}
