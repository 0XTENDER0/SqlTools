using Microsoft.VisualStudio.Core.Imaging;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using SqlTools.Detection;
using SqlTools.Options;
using SqlTools.Parsing;
using SqlTools.Schema;
using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SqlTools.Completions
{
    /// <summary>
    /// SQL completion inside C# strings. It only takes part when the caret is inside a string that is SQL (see
    /// SqlRegionFinder) or when the user explicitly invokes completion (Ctrl+Space) inside any string, so it no
    /// longer pops up in ordinary text.
    /// </summary>
    public class SqlCompletionSource : IAsyncCompletionSource
    {
        private const string DetailKey = "SqlTools.Detail";

        private readonly ITextBuffer _buffer;
        private readonly ITextDocumentFactoryService _documents;

        // ---- icons (the original ids are kept; Column/Snippet use the shared image catalog) ----
        private static readonly ImageElement KeywordIcon = new ImageElement(new ImageId(new Guid("ae27a6b0-e345-4288-96df-5eaf394ee369"), 1589), "Keyword");
        private static readonly ImageElement FunctionIcon = new ImageElement(new ImageId(new Guid("ae27a6b0-e345-4288-96df-5eaf394ee369"), 1913), "Function");
        private static readonly ImageElement OperatorIcon = new ImageElement(new ImageId(new Guid("ae27a6b0-e345-4288-96df-5eaf394ee369"), 2174), "Operator");
        private static readonly ImageElement VariableIcon = new ImageElement(new ImageId(new Guid("ae27a6b0-e345-4288-96df-5eaf394ee369"), 1747), "Variable");
        private static readonly ImageElement DataTypeIcon = new ImageElement(new ImageId(new Guid("ae27a6b0-e345-4288-96df-5eaf394ee369"), 616), "DataType");
        private static readonly ImageElement TableIcon = new ImageElement(new ImageId(new Guid("ae27a6b0-e345-4288-96df-5eaf394ee369"), 3032), "Table");
        private static readonly ImageElement ColumnIcon = FromMoniker(KnownMonikers.Column, "Column");
        private static readonly ImageElement SnippetIcon = FromMoniker(KnownMonikers.Snippet, "Snippet");

        private static ImageElement FromMoniker(ImageMoniker moniker, string name) =>
            new ImageElement(new ImageId(moniker.Guid, moniker.Id), name);

        // ---- filter buttons (Alt + access key toggles) ----
        private static readonly CompletionFilter KeywordFilter = new CompletionFilter("Keyword", "K", KeywordIcon);
        private static readonly CompletionFilter FunctionFilter = new CompletionFilter("Function", "F", FunctionIcon);
        private static readonly CompletionFilter OperatorFilter = new CompletionFilter("Operator", "O", OperatorIcon);
        private static readonly CompletionFilter VariableFilter = new CompletionFilter("Variable", "V", VariableIcon);
        private static readonly CompletionFilter DataTypeFilter = new CompletionFilter("DataType", "D", DataTypeIcon);
        private static readonly CompletionFilter TableFilter = new CompletionFilter("Table / view", "T", TableIcon);
        private static readonly CompletionFilter ColumnFilter = new CompletionFilter("Column", "C", ColumnIcon);
        private static readonly CompletionFilter SnippetFilter = new CompletionFilter("Snippet / join", "S", SnippetIcon);

        private static readonly ImmutableArray<CompletionFilter> KeywordFilters = ImmutableArray.Create(KeywordFilter);
        private static readonly ImmutableArray<CompletionFilter> FunctionFilters = ImmutableArray.Create(FunctionFilter);
        private static readonly ImmutableArray<CompletionFilter> OperatorFilters = ImmutableArray.Create(OperatorFilter);
        private static readonly ImmutableArray<CompletionFilter> VariableFilters = ImmutableArray.Create(VariableFilter);
        private static readonly ImmutableArray<CompletionFilter> DataTypeFilters = ImmutableArray.Create(DataTypeFilter);
        private static readonly ImmutableArray<CompletionFilter> TableFilters = ImmutableArray.Create(TableFilter);
        private static readonly ImmutableArray<CompletionFilter> ColumnFilters = ImmutableArray.Create(ColumnFilter);
        private static readonly ImmutableArray<CompletionFilter> SnippetFilters = ImmutableArray.Create(SnippetFilter);

        // The two calls (InitializeCompletion, then GetCompletionContextAsync) analyse the same spot; remember the first.
        private readonly object _gate = new object();
        private ITextSnapshot _lastSnapshot;
        private int _lastPosition = -1;
        private bool _lastManual;
        private Analysis _lastAnalysis;

        private sealed class Analysis
        {
            public SqlCompletionContext Context;
            public SqlRegion Region;
            public DbSchema Schema;
            public SqlCompletionSettings Settings;
            public int BufferStart;
            public int BufferLength;
        }

        public SqlCompletionSource(ITextBuffer buffer, ITextDocumentFactoryService documents)
        {
            _buffer = buffer;
            _documents = documents;
        }

        public CompletionStartData InitializeCompletion(CompletionTrigger trigger, SnapshotPoint triggerLocation, CancellationToken token)
        {
            try
            {
                if (!SqlToolsOptions.Current.EnableAutoCompleteSuggestions)
                    return CompletionStartData.DoesNotParticipateInCompletion;

                bool manual = trigger.Reason is CompletionTriggerReason.Invoke or CompletionTriggerReason.InvokeAndCommitIfUnique;
                if (!manual)
                {
                    // Only react to typing a name character, '.', '@' or '[' - not to backspace, numbers, punctuation or new lines.
                    if (trigger.Reason != CompletionTriggerReason.Insertion) return CompletionStartData.DoesNotParticipateInCompletion;
                    char c = trigger.Character;
                    if (!(char.IsLetter(c) || c == '_' || c == '.' || c == '@' || c == '[' || c == '#'))
                        return CompletionStartData.DoesNotParticipateInCompletion;
                }

                var analysis = Analyze(triggerLocation, manual);
                if (analysis == null) return CompletionStartData.DoesNotParticipateInCompletion;

                var span = new SnapshotSpan(triggerLocation.Snapshot, analysis.BufferStart, analysis.BufferLength);
                return new CompletionStartData(CompletionParticipation.ProvidesItems, span);
            }
            catch (Exception)
            {
                return CompletionStartData.DoesNotParticipateInCompletion;
            }
        }

        public Task<CompletionContext> GetCompletionContextAsync(IAsyncCompletionSession session, CompletionTrigger trigger, SnapshotPoint triggerLocation, SnapshotSpan applicableToSpan, CancellationToken token)
        {
            try
            {
                bool manual = trigger.Reason is CompletionTriggerReason.Invoke or CompletionTriggerReason.InvokeAndCommitIfUnique;
                var analysis = Analyze(triggerLocation, manual);
                if (analysis == null) return Task.FromResult(EmptyContext());

                var result = SqlCompletionEngine.BuildItems(analysis.Context, analysis.Schema, analysis.Settings);
                if (result == null) return Task.FromResult(EmptyContext());

                var items = result.Items.Select(MakeItem).ToImmutableArray();
                return Task.FromResult(new Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data.CompletionContext(items));
            }
            catch (Exception)
            {
                return Task.FromResult(EmptyContext());
            }
        }

        public Task<object> GetDescriptionAsync(IAsyncCompletionSession session, CompletionItem item, CancellationToken token)
        {
            if (item.Properties.TryGetProperty<string>(DetailKey, out var detail) && !string.IsNullOrEmpty(detail))
                return Task.FromResult<object>(detail);
            return Task.FromResult<object>(null);
        }

        // ---------------------------------------------------------------------------------------------

        private static Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data.CompletionContext EmptyContext() =>
            new Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data.CompletionContext(ImmutableArray<CompletionItem>.Empty);

        private Analysis Analyze(SnapshotPoint point, bool manual)
        {
            lock (_gate)
            {
                if (_lastSnapshot == point.Snapshot && _lastPosition == point.Position && _lastManual == manual)
                    return _lastAnalysis;
            }

            var result = AnalyzeCore(point, manual);

            lock (_gate)
            {
                _lastSnapshot = point.Snapshot;
                _lastPosition = point.Position;
                _lastManual = manual;
                _lastAnalysis = result;
            }
            return result;
        }

        private Analysis AnalyzeCore(SnapshotPoint point, bool manual)
        {
            var snapshot = point.Snapshot;
            int caret = point.Position;

            var region = SqlDocumentModel.For(_buffer).FindRegionAt(snapshot, caret, out int virtualOffset);
            if (region == null) return null;

            // The whole point of the rewrite: strings that aren't SQL don't get SQL popups unless explicitly asked.
            if (!region.IsSql && !manual) return null;

            var settings = SqlToolsOptions.GetCompletion();
            var schema = SqlSchemaService.Instance.GetSchema(DocumentPaths.GetDirectory(_documents, _buffer));

            var context = SqlCompletionEngine.Analyze(region.Text.Text, region.Text.RawQuotes, region.Tokens, virtualOffset, schema, settings,
                                          region.Text.Holes, SqlToolsOptions.GetDatabaseAliases());
            if (context == null) return null;

            if (!region.Text.TryGetBufferRange(context.ReplaceStart, context.ReplaceLength, out int start, out int length))
                return null;

            return new Analysis { Context = context, Region = region, Schema = schema, Settings = settings, BufferStart = start, BufferLength = length };
        }

        private CompletionItem MakeItem(Suggestion s)
        {
            ImageElement icon;
            ImmutableArray<CompletionFilter> filters;
            switch (s.Kind)
            {
                case SuggestionKind.Table:
                case SuggestionKind.View:
                case SuggestionKind.Schema:
                case SuggestionKind.Alias:
                    icon = TableIcon; filters = TableFilters; break;
                case SuggestionKind.Column:
                    icon = ColumnIcon; filters = ColumnFilters; break;
                case SuggestionKind.Function:
                case SuggestionKind.Procedure:
                    icon = FunctionIcon; filters = FunctionFilters; break;
                case SuggestionKind.Operator:
                    icon = OperatorIcon; filters = OperatorFilters; break;
                case SuggestionKind.Variable:
                    icon = VariableIcon; filters = VariableFilters; break;
                case SuggestionKind.DataType:
                    icon = DataTypeIcon; filters = DataTypeFilters; break;
                case SuggestionKind.Snippet:
                case SuggestionKind.Join:
                    icon = SnippetIcon; filters = SnippetFilters; break;
                default:
                    icon = KeywordIcon; filters = KeywordFilters; break;
            }

            var item = new CompletionItem(
                displayText: s.Display,
                source: this,
                icon: icon,
                filters: filters,
                suffix: s.Suffix ?? "",
                insertText: s.Insert,
                sortText: s.Rank.ToString("D2") + s.Display.ToLowerInvariant(),
                filterText: s.Filter ?? s.Display,
                attributeIcons: ImmutableArray<ImageElement>.Empty);

            if (!string.IsNullOrEmpty(s.Detail))
                item.Properties.AddProperty(DetailKey, s.Detail);
            return item;
        }
    }
}
