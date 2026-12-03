using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using SqlTools.Options;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SqlTools.Detection
{
    /// <summary>
    /// One per text buffer. Keeps the Roslyn syntax tree of the latest snapshot (updated incrementally from the
    /// editor's change records, so a keystroke re-parses a few lines rather than the whole file) and hands out the
    /// string regions near a given position. Safe to call from any thread.
    /// </summary>
    internal sealed class SqlDocumentModel
    {
        private sealed class State
        {
            public ITextSnapshot Snapshot;
            public SourceText Text;
            public SyntaxTree Tree;
            public Dictionary<int, SqlRegion> Cache;
            public int SettingsVersion;
            public DetectionSettings Settings;
            public int Incremental;
        }

        private const int MaxIncrementalChain = 400;

        private readonly object _gate = new object();
        private State _state;

        public static SqlDocumentModel For(ITextBuffer buffer) =>
            buffer.Properties.GetOrCreateSingletonProperty(() => new SqlDocumentModel());

        /// <summary>String regions overlapping [start, end] of the snapshot (plus a character of slack each side).</summary>
        public SqlRegions GetRegions(ITextSnapshot snapshot, int start, int end)
        {
            var state = GetState(snapshot);
            int from = Math.Max(0, start - 1);
            int to = Math.Min(snapshot.Length, end + 1);
            var span = TextSpan.FromBounds(from, Math.Max(from, to));
            return new SqlRegions(SqlRegionFinder.Find(state.Tree.GetRoot(), state.Settings, span, state.Cache));
        }

        public SqlRegion FindRegionAt(ITextSnapshot snapshot, int position, out int virtualOffset)
        {
            var regions = GetRegions(snapshot, position, position);
            return regions.FindAt(position, out virtualOffset);
        }

        private State GetState(ITextSnapshot snapshot)
        {
            int settingsVersion = SqlToolsOptions.Version;

            lock (_gate)
            {
                var current = _state;
                if (current != null && current.Snapshot == snapshot && current.SettingsVersion == settingsVersion)
                    return current;

                // A caller holding an older snapshot than the one we track: answer from a throw-away tree and leave the cache alone.
                if (current != null && current.Snapshot.Version.VersionNumber > snapshot.Version.VersionNumber)
                    return Parse(snapshot, null, settingsVersion);

                var next = Parse(snapshot, current, settingsVersion);
                _state = next;
                return next;
            }
        }

        private static State Parse(ITextSnapshot snapshot, State previous, int settingsVersion)
        {
            string full = snapshot.GetText();
            SourceText text = null;
            SyntaxTree tree = null;
            int incremental = 0;

            if (previous != null && previous.Incremental < MaxIncrementalChain &&
                previous.Snapshot.TextBuffer == snapshot.TextBuffer &&
                previous.Snapshot.Version.VersionNumber < snapshot.Version.VersionNumber)
            {
                try
                {
                    var candidate = previous.Text;
                    for (var v = previous.Snapshot.Version; v != null && v.VersionNumber < snapshot.Version.VersionNumber; v = v.Next)
                        candidate = candidate.WithChanges(v.Changes.Select(c => new TextChange(new TextSpan(c.OldPosition, c.OldLength), c.NewText)));

                    // Never trust an incremental update blindly: if it doesn't reproduce the editor text exactly, start over.
                    if (candidate.Length == full.Length && candidate.ToString() == full)
                    {
                        text = candidate;
                        tree = previous.Tree.WithChangedText(candidate);
                        incremental = previous.Incremental + 1;
                    }
                }
                catch (Exception)
                {
                    text = null;
                    tree = null;
                }
            }

            if (tree == null)
            {
                text = SourceText.From(full);
                tree = CSharpSyntaxTree.ParseText(text);
            }

            return new State
            {
                Snapshot = snapshot,
                Text = text,
                Tree = tree,
                Cache = new Dictionary<int, SqlRegion>(),
                SettingsVersion = settingsVersion,
                Settings = SqlToolsOptions.GetDetection(),
                Incremental = incremental
            };
        }
    }

    internal static class DocumentPaths
    {
        /// <summary>Folder of the file behind a buffer (used to find a sqltools.schema.json), or null.</summary>
        public static string GetDirectory(ITextDocumentFactoryService factory, ITextBuffer buffer)
        {
            try
            {
                if (factory != null && factory.TryGetTextDocument(buffer, out var doc) && !string.IsNullOrEmpty(doc.FilePath))
                    return Path.GetDirectoryName(doc.FilePath);
            }
            catch (Exception) { }
            return null;
        }
    }
}
