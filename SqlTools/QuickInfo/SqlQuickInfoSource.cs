using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Language.StandardClassification;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Utilities;
using SqlTools.Detection;
using SqlTools.Options;
using SqlTools.Parsing;
using SqlTools.Schema;
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SqlTools.QuickInfo
{
    [Export(typeof(IAsyncQuickInfoSourceProvider))]
    [Name("SqlTools quick info")]
    [ContentType("csharp")]
    [Order(Before = "Default Quick Info Presenter")]
    internal sealed class SqlQuickInfoSourceProvider : IAsyncQuickInfoSourceProvider
    {
#pragma warning disable 649
        [Import]
        private readonly ITextDocumentFactoryService DocumentFactory;
#pragma warning restore 649

        public IAsyncQuickInfoSource TryCreateQuickInfoSource(ITextBuffer textBuffer) =>
            new SqlQuickInfoSource(textBuffer, DocumentFactory);
    }

    /// <summary>Hover over a known table or alias.column inside SQL to see its type, nullability and keys.</summary>
    internal sealed class SqlQuickInfoSource : IAsyncQuickInfoSource
    {
        private const int MaxColumnsShown = 15;
        private readonly ITextBuffer _buffer;
        private readonly ITextDocumentFactoryService _documents;

        public SqlQuickInfoSource(ITextBuffer buffer, ITextDocumentFactoryService documents)
        {
            _buffer = buffer;
            _documents = documents;
        }

        public Task<QuickInfoItem> GetQuickInfoItemAsync(IAsyncQuickInfoSession session, CancellationToken cancellationToken)
        {
            try
            {
                if (!SqlToolsOptions.Current.EnableQuickInfo) return Task.FromResult<QuickInfoItem>(null);

                var snapshot = _buffer.CurrentSnapshot;
                var trigger = session.GetTriggerPoint(snapshot);
                if (!trigger.HasValue) return Task.FromResult<QuickInfoItem>(null);

                var region = SqlDocumentModel.For(_buffer).FindRegionAt(snapshot, trigger.Value.Position, out int offset);
                if (region == null || !region.IsSql) return Task.FromResult<QuickInfoItem>(null);

                var schema = SqlSchemaService.Instance.GetSchema(DocumentPaths.GetDirectory(_documents, _buffer));
                if (schema == null) return Task.FromResult<QuickInfoItem>(null);

                var model = SqlModelBuilder.Build(region.Text.Text, region.Tokens, region.Text.RawQuotes, region.Text.Holes, SqlToolsOptions.GetDatabaseAliases());
                string directory = DocumentPaths.GetDirectory(_documents, _buffer);
                var symbol = SqlDiagnosticsEngine.Resolve(model, schema, offset);

                SqlSelectList.OutputColumn selected = null;
                try
                {
                    var output = SqlSelectList.ReadTopLevel(model, schema);
                    selected = output?.Columns.FirstOrDefault(c => !c.FromStar && offset >= c.Start && offset <= c.Start + c.Length);
                }
                catch (Exception) { /* hover must never fail */ }

                if (symbol == null && selected == null) return Task.FromResult<QuickInfoItem>(null);

                int symStart = symbol != null ? symbol.Start : selected.Start;
                int symLength = symbol != null ? symbol.Length : selected.Length;
                if (!region.Text.TryGetBufferRange(symStart, symLength, out int start, out int length) || length <= 0)
                    return Task.FromResult<QuickInfoItem>(null);

                var applicableTo = snapshot.CreateTrackingSpan(start, length, SpanTrackingMode.EdgeInclusive);
                var mapping = selected == null ? null : MappingLines(selected, region.ResultType, directory);
                return Task.FromResult(new QuickInfoItem(applicableTo, BuildContent(symbol, selected, mapping)));
            }
            catch (Exception)
            {
                return Task.FromResult<QuickInfoItem>(null);
            }
        }

        private static List<object> SymbolLines(ResolvedSymbol s)
        {
            var lines = new List<object>();

            if (s.Column != null)
            {
                lines.Add(new ClassifiedTextElement(
                    new ClassifiedTextRun(PredefinedClassificationTypeNames.Keyword, "column "),
                    new ClassifiedTextRun(PredefinedClassificationTypeNames.Identifier, s.Table.FullName + "." + s.Column.Name)));
                lines.Add(new ClassifiedTextElement(
                    new ClassifiedTextRun(PredefinedClassificationTypeNames.Identifier,
                        (string.IsNullOrEmpty(s.Column.Type) ? "expression" : s.Column.Type + (s.Column.Nullable ? " NULL" : " NOT NULL")) + (s.Column.Pk ? "   · primary key" : ""))));
                var fk = s.Table.ForeignKeys.FirstOrDefault(f => f.Columns.Any(c => string.Equals(c, s.Column.Name, StringComparison.OrdinalIgnoreCase)));
                if (fk != null)
                {
                    lines.Add(new ClassifiedTextElement(
                        new ClassifiedTextRun(PredefinedClassificationTypeNames.Comment, "→ references " + fk.RefSchema + "." + fk.RefTable + "(" + string.Join(", ", fk.RefColumns) + ")")));
                }
            }
            else
            {
                lines.Add(new ClassifiedTextElement(
                    new ClassifiedTextRun(PredefinedClassificationTypeNames.Keyword, s.Table.Synthetic ? s.Table.SyntheticKind + " " : s.Table.IsView ? "view " : "table "),
                    new ClassifiedTextRun(PredefinedClassificationTypeNames.Identifier, s.Table.FullName + (s.Alias != null ? "  (alias " + s.Alias + ")" : ""))));

                foreach (var c in s.Table.Columns.Take(MaxColumnsShown))
                {
                    lines.Add(new ClassifiedTextElement(
                        new ClassifiedTextRun(PredefinedClassificationTypeNames.Identifier, (c.Pk ? "[PK] " : "       ") + c.Name),
                        new ClassifiedTextRun(PredefinedClassificationTypeNames.Comment, "  " + c.Type + (c.Nullable ? "" : " NOT NULL"))));
                }

                if (s.Table.Columns.Count > MaxColumnsShown)
                {
                    lines.Add(new ClassifiedTextElement(
                        new ClassifiedTextRun(PredefinedClassificationTypeNames.Comment, "… and " + (s.Table.Columns.Count - MaxColumnsShown) + " more")));
                }
            }

            return lines;
        }
        private static object BuildContent(ResolvedSymbol s, SqlSelectList.OutputColumn col, IEnumerable<object> mapping)
        {
            var lines = new List<object>();
            if (s != null)
            {
                lines.AddRange(SymbolLines(s));
            }
            else
            {
                lines.Add(new ClassifiedTextElement(
                    new ClassifiedTextRun(PredefinedClassificationTypeNames.Keyword, "result column "),
                    new ClassifiedTextRun(PredefinedClassificationTypeNames.Identifier, col.Name)));
                lines.Add(new ClassifiedTextElement(
                    new ClassifiedTextRun(PredefinedClassificationTypeNames.Identifier,
                        string.IsNullOrEmpty(col.Type) ? "expression" : col.Type + (col.Nullable ? " NULL" : " NOT NULL"))));
            }
            if (mapping != null) lines.AddRange(mapping);
            return new ContainerElement(ContainerElementStyle.Stacked, lines);
        }

        private static readonly HashSet<string> ValueTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "int", "long", "short", "byte", "bool", "decimal", "double", "float", "DateTime", "DateTimeOffset", "TimeSpan", "Guid"
        };

        private List<object> MappingLines(SqlSelectList.OutputColumn col, string resultType, string directory)
        {
            var lines = new List<object>();
            if (resultType == null) return lines;
            var map = ResultClassIndex.Instance.GetColumnMap(directory, resultType);
            if (map == null) return lines;                                   // class unknown (not scanned yet / outside the solution)

            if (map.TryGetValue(col.Name, out var member))
            {
                lines.Add(new ClassifiedTextElement(
                    new ClassifiedTextRun(PredefinedClassificationTypeNames.Keyword, "→ "),
                    new ClassifiedTextRun(PredefinedClassificationTypeNames.Identifier, resultType + "." + member.Property + " : " + member.Type)));

                bool columnNullable = !string.IsNullOrEmpty(col.Type) && col.Nullable;
                if (columnNullable && ValueTypes.Contains(member.Type))
                    lines.Add(new ClassifiedTextElement(
                        new ClassifiedTextRun(PredefinedClassificationTypeNames.Comment, "⚠ the column allows NULL, the property is not nullable")));
            }
            else
            {
                lines.Add(new ClassifiedTextElement(
                    new ClassifiedTextRun(PredefinedClassificationTypeNames.Comment, "→ " + resultType + " has no mapping for this column")));
            }
            return lines;
        }

        public void Dispose() { }
    }
}
