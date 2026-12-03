using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using SqlTools.Detection;
using SqlTools.Options;
using System;
using System.Collections.Generic;

namespace SqlTools.Classifiers
{
    /// <summary>
    /// Colours SQL inside C# strings. All the thinking (what is SQL, where are the tokens) happens in
    /// SqlDocumentModel / SqlRegion; this class only translates colour ranges into classification spans.
    /// </summary>
    internal sealed class SqlClassifier : IClassifier
    {
        // A change containing one of these can alter which text is a string, a comment or SQL further down the file.
        private static readonly char[] StructuralChars = { '"', '\'', '/', '*', '\n', '\r', '@', '$', '{', '}', '\\' };

        private readonly ITextBuffer _buffer;
        private readonly IClassificationType[] _types;
        private int _seenOptionsVersion;

        public event EventHandler<ClassificationChangedEventArgs> ClassificationChanged;

        internal SqlClassifier(ITextBuffer buffer, IClassificationTypeRegistryService registry)
        {
            _buffer = buffer;
            _seenOptionsVersion = SqlToolsOptions.Version;

            // Order must match the SqlClass enum.
            string[] names =
            {
                "Sql-Keyword", "Sql-Operator", "Sql-Function", "Sql-Variable", "Sql-Literal",
                "Sql-StringLiteral", "Sql-Comment", "Sql-Defined", "Sql-DataType"
            };
            _types = new IClassificationType[names.Length];
            for (int i = 0; i < names.Length; i++) _types[i] = registry.GetClassificationType(names[i]);

            _buffer.ChangedLowPriority += OnBufferChanged;
        }

        public IList<ClassificationSpan> GetClassificationSpans(SnapshotSpan span)
        {
            var result = new List<ClassificationSpan>();
            try
            {
                CheckOptionsChanged(span.Snapshot);

                if (!SqlToolsOptions.Current.EnableColoring || span.IsEmpty) return result;

                var regions = SqlDocumentModel.For(_buffer).GetRegions(span.Snapshot, span.Start.Position, span.End.Position);
                foreach (var region in regions.ActiveIntersecting(span.Start.Position, span.End.Position))
                {
                    foreach (var range in region.GetHighlights())
                    {
                        if (range.End <= span.Start.Position || range.Start >= span.End.Position) continue;
                        if (range.End > span.Snapshot.Length) continue;
                        var type = _types[(int)range.Class];
                        if (type == null) continue;
                        result.Add(new ClassificationSpan(new SnapshotSpan(span.Snapshot, range.Start, range.Length), type));
                    }
                }
            }
            catch (Exception)
            {
                // A classifier must never take the editor down; worst case a string stays uncoloured.
                result.Clear();
            }
            return result;
        }

        private void OnBufferChanged(object sender, TextContentChangedEventArgs e)
        {
            int first = int.MaxValue;
            bool structural = false;
            foreach (var change in e.Changes)
            {
                first = Math.Min(first, change.NewPosition);
                if (change.NewText.IndexOfAny(StructuralChars) >= 0 || change.OldText.IndexOfAny(StructuralChars) >= 0)
                    structural = true;
            }
            if (!structural || first == int.MaxValue) return;
            Raise(new SnapshotSpan(e.After, first, e.After.Length - first));
        }

        private void CheckOptionsChanged(ITextSnapshot snapshot)
        {
            int v = SqlToolsOptions.Version;
            if (v == _seenOptionsVersion) return;
            _seenOptionsVersion = v;

            // Re-colour everything, but not from inside a classification request.
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                var current = _buffer.CurrentSnapshot;
                Raise(new SnapshotSpan(current, 0, current.Length));
            });
        }

        private void Raise(SnapshotSpan span)
        {
            ClassificationChanged?.Invoke(this, new ClassificationChangedEventArgs(span));
        }
    }
}
