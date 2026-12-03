using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;
using SqlTools.Detection;
using SqlTools.Schema;
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;

namespace SqlTools.Diagnostics
{
    [Export(typeof(ITaggerProvider))]
    [ContentType("csharp")]
    [TagType(typeof(IErrorTag))]
    [Name("SqlTools unknown table/column squiggles")]
    internal sealed class SqlDiagnosticsTaggerProvider : ITaggerProvider
    {
#pragma warning disable 649
        [Import]
        private readonly ITextDocumentFactoryService DocumentFactory;
#pragma warning restore 649

        public ITagger<T> CreateTagger<T>(ITextBuffer buffer) where T : ITag
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            return buffer.Properties.GetOrCreateSingletonProperty(() => new SqlDiagnosticsTagger(buffer, DocumentFactory)) as ITagger<T>;
        }
    }

    /// <summary>
    /// Green squiggles for the problems found in SQL strings: unknown tables and columns (with a "did you mean" hint),
    /// selected columns the result class has no property for, and C# values put into SQL the wrong way. The checks live in
    /// <see cref="SqlDiagnosticsService"/>; the same results feed the quick fixes (Ctrl+.).
    /// </summary>
    internal sealed class SqlDiagnosticsTagger : ITagger<IErrorTag>, ISchemaListener, IClassIndexListener
    {
        // A change containing one of these can alter where strings begin and end further down the file.
        private static readonly char[] StructuralChars = { '"', '@', '$', '\\', '/', '*', '{', '}' };

        private readonly ITextBuffer _buffer;
        private readonly ITextDocumentFactoryService _documents;

        public event EventHandler<SnapshotSpanEventArgs> TagsChanged;

        public SqlDiagnosticsTagger(ITextBuffer buffer, ITextDocumentFactoryService documents)
        {
            _buffer = buffer;
            _documents = documents;
            _buffer.ChangedLowPriority += OnBufferChanged;
            SqlSchemaService.Instance.AddListener(this);       // weak: does not keep this tagger (or the buffer) alive
            ResultClassIndex.Instance.AddListener(this);
        }

        public IEnumerable<ITagSpan<IErrorTag>> GetTags(NormalizedSnapshotSpanCollection spans)
        {
            var tags = new List<ITagSpan<IErrorTag>>();
            try
            {
                if (spans == null || spans.Count == 0) return tags;

                var snapshot = spans[0].Snapshot;
                var emitted = new HashSet<(int, int, string)>();
                foreach (var span in spans)
                {
                    foreach (var d in SqlDiagnosticsService.Compute(_buffer, _documents, snapshot, span.Start.Position, span.End.Position))
                    {
                        if (!emitted.Add((d.Span.Start, d.Span.Length, d.Message))) continue;
                        tags.Add(new TagSpan<IErrorTag>(new SnapshotSpan(snapshot, d.Span),
                        new ErrorTag(d.IsSyntax ? PredefinedErrorTypeNames.SyntaxError : PredefinedErrorTypeNames.Warning, d.Message)));
                    }
                }
            }
            catch (Exception)
            {
                tags.Clear();
            }
            return tags;
        }

        /// <summary>
        /// Re-query only what an edit can have changed: the lines it touched and the strings that overlap them. An edit that moves
        /// string boundaries (a quote, @, $ ...) re-queries from there to the end of the file.
        /// </summary>
        private void OnBufferChanged(object sender, TextContentChangedEventArgs e)
        {
            try
            {
                var snapshot = e.After;
                int first = int.MaxValue, last = -1;
                bool structural = false;
                foreach (var change in e.Changes)
                {
                    first = Math.Min(first, change.NewPosition);
                    last = Math.Max(last, change.NewEnd);
                    if (change.NewText.IndexOfAny(StructuralChars) >= 0 || change.OldText.IndexOfAny(StructuralChars) >= 0) structural = true;
                }
                if (last < 0) return;

                first = Math.Min(first, snapshot.Length);
                last = Math.Min(last, snapshot.Length);
                int from = snapshot.GetLineFromPosition(first).Start.Position;
                int to = snapshot.GetLineFromPosition(last).End.Position;

                if (structural) { Raise(snapshot, from, snapshot.Length); return; }

                // widen to whole strings (a verbatim / raw string can span many lines)
                foreach (var region in SqlDocumentModel.For(_buffer).GetRegions(snapshot, from, to).All)
                {
                    if (region.BufferEnd < from || region.BufferStart > to) continue;
                    from = Math.Min(from, region.BufferStart);
                    to = Math.Max(to, region.BufferEnd);
                }
                Raise(snapshot, from, to);
            }
            catch (Exception)
            {
                RaiseAll(e.After);
            }
        }

        public void OnSchemaChanged() => RaiseAll(_buffer.CurrentSnapshot);

        public void OnClassIndexChanged() => RaiseAll(_buffer.CurrentSnapshot);

        private void RaiseAll(ITextSnapshot snapshot) => Raise(snapshot, 0, snapshot.Length);

        private void Raise(ITextSnapshot snapshot, int from, int to)
        {
            from = Math.Max(0, Math.Min(from, snapshot.Length));
            to = Math.Max(from, Math.Min(to, snapshot.Length));
            TagsChanged?.Invoke(this, new SnapshotSpanEventArgs(new SnapshotSpan(snapshot, from, to - from)));
        }
    }
}
