using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;
using SqlTools.Commands;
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

namespace SqlTools.Diagnostics;

[Export(typeof(ISuggestedActionsSourceProvider))]
[Name("SqlTools quick fixes")]
[ContentType("csharp")]
internal sealed class SqlQuickFixProvider : ISuggestedActionsSourceProvider
{
#pragma warning disable 649
    [Import] private readonly ITextDocumentFactoryService DocumentFactory;
    [Import] private readonly SVsServiceProvider ServiceProvider;
    [Import] private readonly IVsEditorAdaptersFactoryService AdaptersFactory;
#pragma warning restore 649

    public ISuggestedActionsSource CreateSuggestedActionsSource(ITextView textView, ITextBuffer textBuffer)
    {
        if (textView == null || textBuffer == null || textView.TextBuffer != textBuffer) return null;
        return new SqlQuickFixSource(textBuffer, DocumentFactory, ServiceProvider, AdaptersFactory);
    }
}

/// <summary>
/// Ctrl+. on a SQL squiggle: "Change to 'Users'", "Wrap in mn.sql_num(...)", "Use mn.sql_num instead", ...
/// and, anywhere inside a SQL string, "Copy C# class for this query".
/// </summary>
internal sealed class SqlQuickFixSource : ISuggestedActionsSource
{
    private readonly ITextBuffer _buffer;
    private readonly ITextDocumentFactoryService _documents;
    private readonly IServiceProvider _services;
    private readonly IVsEditorAdaptersFactoryService _adapters;

    public SqlQuickFixSource(ITextBuffer buffer, ITextDocumentFactoryService documents, IServiceProvider services, IVsEditorAdaptersFactoryService adapters)
    {
        _buffer = buffer;
        _documents = documents;
        _services = services;
        _adapters = adapters;
    }

    public event EventHandler<EventArgs> SuggestedActionsChanged { add { } remove { } }

    public Task<bool> HasSuggestedActionsAsync(ISuggestedActionCategorySet requestedActionCategories, SnapshotSpan range, CancellationToken cancellationToken)
    {
        return Task.Run(() => Collect(requestedActionCategories, range).Count > 0, cancellationToken);
    }

    public IEnumerable<SuggestedActionSet> GetSuggestedActions(ISuggestedActionCategorySet requestedActionCategories, SnapshotSpan range, CancellationToken cancellationToken)
    {
        var sets = new List<SuggestedActionSet>();
        try
        {
            var actions = Collect(requestedActionCategories, range);
            var fixes = actions.Where(a => a is SqlFixAction or AddPropertyAction).ToList();
            var others = actions.Where(a => a is not SqlFixAction and not AddPropertyAction).ToList();
            if (fixes.Count > 0)
                sets.Add(new SuggestedActionSet(PredefinedSuggestedActionCategoryNames.ErrorFix, fixes, applicableToSpan: range));
            if (others.Count > 0)
                sets.Add(new SuggestedActionSet(PredefinedSuggestedActionCategoryNames.Refactoring, others, applicableToSpan: range));
        }
        catch (Exception) { /* a quick-fix source must never take the editor down */ }
        return sets;
    }

    public bool TryGetTelemetryId(out Guid telemetryId)
    {
        telemetryId = Guid.Empty;
        return false;
    }

    public void Dispose() { }

    // ------------------------------------------------------------------------------------------------

    private List<ISuggestedAction> Collect(ISuggestedActionCategorySet categories, SnapshotSpan range)
    {
        var actions = new List<ISuggestedAction>();
        try
        {
            var snapshot = range.Snapshot;
            int start = range.Start.Position, end = range.End.Position;

            if (categories == null || categories.Contains(PredefinedSuggestedActionCategoryNames.ErrorFix))
            {
                var titles = new HashSet<string>();
                foreach (var d in SqlDiagnosticsService.Compute(_buffer, _documents, snapshot, start, end))
                {
                    if (d.Span.End < start || d.Span.Start > end) continue;
                    foreach (var fix in d.Fixes)
                    {
                        if (titles.Add(fix.Title + "|" + fix.Span.Start))
                        {
                            var action = MakeFix(snapshot, fix);
                            if (action != null) actions.Add(action);
                        }
                    }
                }
            }

            if (categories == null || categories.Contains(PredefinedSuggestedActionCategoryNames.Refactoring))
            {
                var copy = CopyClassAction(snapshot, start);
                if (copy != null) actions.Add(copy);

                var format = FormatAction(snapshot, start);
                if (format != null) actions.Add(format);

                var usages = FindUsagesAction(snapshot, start);
                if (usages != null) actions.Add(usages);
            }
        }
        catch (Exception) { actions.Clear(); }
        return actions;
    }
    private ISuggestedAction MakeFix(ITextSnapshot snapshot, BufferFix fix)
    {
        if (fix.AddProperty == null) return new SqlFixAction(_buffer, snapshot, fix);
        string file = ResultClassIndex.Instance.FindFile(DocumentPaths.GetDirectory(_documents, _buffer), fix.AddProperty.TypeName);
        return file == null ? null : new AddPropertyAction(_services, _adapters, file, fix.AddProperty);
    }
    private ISuggestedAction FormatAction(ITextSnapshot snapshot, int position)
    {
        var region = SqlDocumentModel.For(_buffer).FindRegionAt(snapshot, position, out _);
        if (region == null || !region.IsSql || region.Format == null) return null;
        if (region.Text.Holes.Any(h => h.Count != 1 || h.SourceStart < 0)) return null;
        return new FormatSqlAction(_buffer, snapshot.CreateTrackingPoint(position, PointTrackingMode.Positive), _services);
    }
    private ISuggestedAction FindUsagesAction(ITextSnapshot snapshot, int position)
    {
        var region = SqlDocumentModel.For(_buffer).FindRegionAt(snapshot, position, out int offset);
        if (region == null || !region.IsSql) return null;

        string directory = DocumentPaths.GetDirectory(_documents, _buffer);
        var schema = SqlSchemaService.Instance.GetSchema(directory);
        if (schema == null) return null;

        var model = SqlModelBuilder.Build(region.Text.Text, region.Tokens, region.Text.RawQuotes, region.Text.Holes, SqlToolsOptions.GetDatabaseAliases());
        var symbol = SqlDiagnosticsEngine.Resolve(model, schema, offset);
        if (symbol?.Table == null || symbol.Table.Synthetic) return null;

        string root = ResultClassIndex.FindRoot(directory);
        if (root == null) return null;
        return new FindUsagesAction(root, directory, TableName.From(symbol.Table), symbol.Column?.Name);
    }
    private ISuggestedAction CopyClassAction(ITextSnapshot snapshot, int position)
    {
        var region = SqlDocumentModel.For(_buffer).FindRegionAt(snapshot, position, out _);
        if (region == null || !region.IsSql) return null;

        var schema = SqlSchemaService.Instance.GetSchema(DocumentPaths.GetDirectory(_documents, _buffer));
        var model = SqlModelBuilder.Build(region.Text.Text, region.Tokens, region.Text.RawQuotes, region.Text.Holes, SqlToolsOptions.GetDatabaseAliases());
        var output = SqlSelectList.ReadTopLevel(model, schema);
        if (output == null || output.Columns.Count == 0) return null;

        var o = SqlToolsOptions.Current;
        string className = region.ResultType ?? "QueryResult";
        return new CopyClassAction(className,
            SqlResultMapping.GenerateClass(className, output.Columns, o.GenerateDbColumnAttributes, o.GeneratedClassBase,
                                           ResultClassIndex.ColumnAttributes[0]),
            output.Complete);
    }
}

/// <summary>Replaces a range of the buffer.</summary>
internal sealed class SqlFixAction : ISuggestedAction
{
    private readonly ITextBuffer _buffer;
    private readonly ITrackingSpan _span;
    private readonly string _text;

    public SqlFixAction(ITextBuffer buffer, ITextSnapshot snapshot, BufferFix fix)
    {
        _buffer = buffer;
        _span = snapshot.CreateTrackingSpan(fix.Span, SpanTrackingMode.EdgeExclusive);
        _text = fix.Text;
        DisplayText = fix.Title;
    }

    public string DisplayText { get; }
    public ImageMoniker IconMoniker => default(ImageMoniker);
    public string IconAutomationText => null;
    public string InputGestureText => null;
    public bool HasActionSets => false;
    public bool HasPreview => false;

    public Task<IEnumerable<SuggestedActionSet>> GetActionSetsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IEnumerable<SuggestedActionSet>>(null);

    public Task<object> GetPreviewAsync(CancellationToken cancellationToken) => Task.FromResult<object>(null);

    public void Invoke(CancellationToken cancellationToken)
    {
        var span = _span.GetSpan(_buffer.CurrentSnapshot);
        _buffer.Replace(span, _text);
    }

    public bool TryGetTelemetryId(out Guid telemetryId)
    {
        telemetryId = Guid.Empty;
        return false;
    }

    public void Dispose() { }
}

/// <summary>Puts a C# class with one property per selected column on the clipboard.</summary>
internal sealed class CopyClassAction : ISuggestedAction
{
    private readonly string _code;

    public CopyClassAction(string className, string code, bool complete)
    {
        _code = code;
        DisplayText = "Copy C# class '" + className + "' for this query" + (complete ? "" : " (some columns unknown)");
    }

    public string DisplayText { get; }
    public ImageMoniker IconMoniker => default(ImageMoniker);
    public string IconAutomationText => null;
    public string InputGestureText => null;
    public bool HasActionSets => false;
    public bool HasPreview => false;

    public Task<IEnumerable<SuggestedActionSet>> GetActionSetsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IEnumerable<SuggestedActionSet>>(null);

    public Task<object> GetPreviewAsync(CancellationToken cancellationToken) => Task.FromResult<object>(null);

    public void Invoke(CancellationToken cancellationToken)
    {
        try { System.Windows.Clipboard.SetText(_code); }
        catch (Exception) { /* the clipboard can be locked by another process; nothing sensible to do */ }
    }

    public bool TryGetTelemetryId(out Guid telemetryId)
    {
        telemetryId = Guid.Empty;
        return false;
    }

    public void Dispose() { }
}
/// <summary>Lists every SQL string of the solution that uses the table or column under the caret (Output window).</summary>
internal sealed class FindUsagesAction : ISuggestedAction
{
    private readonly string _root;
    private readonly string _directory;
    private readonly TableName _table;
    private readonly string _column;

    public FindUsagesAction(string root, string directory, TableName table, string column)
    {
        _root = root; _directory = directory; _table = table; _column = column;
        DisplayText = string.IsNullOrEmpty(column)
            ? "Find SQL usages of table '" + table.Display + "' in the solution"
            : "Find SQL usages of column '" + table.Display + "." + column + "' in the solution";
    }

    public string DisplayText { get; }
    public ImageMoniker IconMoniker => default;
    public string IconAutomationText => null;
    public string InputGestureText => null;
    public bool HasActionSets => false;
    public bool HasPreview => false;
    public Task<IEnumerable<SuggestedActionSet>> GetActionSetsAsync(CancellationToken ct) => Task.FromResult<IEnumerable<SuggestedActionSet>>(null);
    public Task<object> GetPreviewAsync(CancellationToken ct) => Task.FromResult<object>(null);
    public bool TryGetTelemetryId(out Guid id) { id = Guid.Empty; return false; }
    public void Dispose() { }

    public void Invoke(CancellationToken cancellationToken) => SqlUsageCommands.StartFind(_root, _directory, _table, _column);
}
/// <summary>Re-writes the SQL of the string under the caret (uppercase keywords, one clause per line).</summary>
internal sealed class FormatSqlAction : ISuggestedAction
{
    private readonly ITextBuffer _buffer;
    private readonly ITrackingPoint _point;
    private readonly IServiceProvider _services;

    public FormatSqlAction(ITextBuffer buffer, ITrackingPoint point, IServiceProvider services)
    {
        _buffer = buffer; _point = point; _services = services;
    }

    public string DisplayText => "Format SQL (uppercase keywords)";
    public ImageMoniker IconMoniker => default;
    public string IconAutomationText => null;
    public string InputGestureText => null;
    public bool HasActionSets => false;
    public bool HasPreview => false;
    public Task<IEnumerable<SuggestedActionSet>> GetActionSetsAsync(CancellationToken ct) => Task.FromResult<IEnumerable<SuggestedActionSet>>(null);
    public Task<object> GetPreviewAsync(CancellationToken ct) => Task.FromResult<object>(null);
    public bool TryGetTelemetryId(out Guid id) { id = Guid.Empty; return false; }
    public void Dispose() { }

    public void Invoke(CancellationToken cancellationToken)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            var snapshot = _buffer.CurrentSnapshot;
            int position = _point.GetPosition(snapshot);
            var region = SqlDocumentModel.For(_buffer).FindRegionAt(snapshot, position, out _);
            var target = region?.Format;
            if (target == null) return;

            var o = SqlToolsOptions.Current;
            string content = snapshot.GetText(target.Start, target.End - target.Start);
            var line = snapshot.GetLineFromPosition(target.Start);
            string baseIndent = new string(line.GetText().TakeWhile(char.IsWhiteSpace).ToArray());
            string newline = line.GetLineBreakText();
            if (string.IsNullOrEmpty(newline)) newline = Environment.NewLine;

            var outcome = SqlFormatter.Format(content, target.Start, target.Style, target.Interpolated, region.Text.Holes, baseIndent, newline,
                new FormatSettings { UppercaseFunctions = o.FormatUppercaseFunctions, IncludeSemicolons = o.FormatIncludeSemicolons });

            if (!outcome.Ok) { Tell(outcome.Error); return; }
            if (outcome.Content != content)
                _buffer.Replace(new Span(target.Start, target.End - target.Start), outcome.Content);      // one undo step
        }
        catch (Exception ex) { Tell("Format failed: " + ex.Message); }
    }

    private void Tell(string message) =>
        VsShellUtilities.ShowMessageBox(_services, message, "Sql Tools ++", OLEMSGICON.OLEMSGICON_INFO, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
}
/// <summary>Opens the class file and inserts a property for a selected column.</summary>
internal sealed class AddPropertyAction : ISuggestedAction
{
    private readonly IServiceProvider _services;
    private readonly IVsEditorAdaptersFactoryService _adapters;
    private readonly string _file;
    private readonly AddPropertyRequest _request;

    public AddPropertyAction(IServiceProvider services, IVsEditorAdaptersFactoryService adapters, string file, AddPropertyRequest request)
    {
        _services = services; _adapters = adapters; _file = file; _request = request;
        DisplayText = "Add '" + request.Column + "' to " + request.TypeName + "  (" + System.IO.Path.GetFileName(file) + ")";
    }

    public string DisplayText { get; }
    public ImageMoniker IconMoniker => default(ImageMoniker);
    public string IconAutomationText => null;
    public string InputGestureText => null;
    public bool HasActionSets => false;
    public bool HasPreview => false;
    public Task<IEnumerable<SuggestedActionSet>> GetActionSetsAsync(CancellationToken ct) => Task.FromResult<IEnumerable<SuggestedActionSet>>(null);
    public Task<object> GetPreviewAsync(CancellationToken ct) => Task.FromResult<object>(null);
    public bool TryGetTelemetryId(out Guid id) { id = Guid.Empty; return false; }
    public void Dispose() { }

    public void Invoke(CancellationToken cancellationToken)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            VsShellUtilities.OpenDocument(_services, _file, Guid.Empty, out IVsUIHierarchy hierarchy, out uint itemId, out IVsWindowFrame frame);
            var view = _adapters.GetWpfTextView(VsShellUtilities.GetTextView(frame));
            if (view == null) return;

            var buffer = view.TextBuffer;
            // computed from the editor's current text, so unsaved edits in that file are respected
            var insertion = ClassEditor.BuildInsertion(buffer.CurrentSnapshot.GetText(), _request.TypeName, _request.Column,
                                                       _request.CSharpType, SqlToolsOptions.Current.GenerateDbColumnAttributes);
            if (insertion == null) { Tell("Class " + _request.TypeName + " was not found in " + _file); return; }

            buffer.Insert(insertion.Position, insertion.Text);
            var span = new SnapshotSpan(buffer.CurrentSnapshot, insertion.Position, insertion.Text.Length);
            view.Caret.MoveTo(span.End);
            view.ViewScroller.EnsureSpanVisible(span);
        }
        catch (Exception ex) { Tell("Could not add the property: " + ex.Message); }
    }

    private void Tell(string message) =>
        VsShellUtilities.ShowMessageBox(_services, message, "Sql Tools ++", OLEMSGICON.OLEMSGICON_INFO, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
}