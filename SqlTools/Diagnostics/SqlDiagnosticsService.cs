using Microsoft.VisualStudio.Text;
using SqlTools.Detection;
using SqlTools.Options;
using SqlTools.Parsing;
using SqlTools.Schema;
using System.Collections.Generic;

namespace SqlTools.Diagnostics
{
    /// <summary>A fix with its range in editor coordinates.</summary>
    internal sealed class BufferFix
    {
        public string Title;
        public Span Span;
        public string Text;
        public AddPropertyRequest AddProperty;
    }

    /// <summary>A problem found in a SQL string, positioned in the editor.</summary>
    internal sealed class BufferDiagnostic
    {
        public Span Span;
        public string Message;
        public SqlRegion Region;
        public bool IsSyntax;
        public List<BufferFix> Fixes = new List<BufferFix>();
    }

    /// <summary>
    /// Runs every check on the SQL strings overlapping a range and maps the results to editor positions. Used both for the
    /// squiggles and for the quick fixes, so the two always agree.
    /// </summary>
    internal static class SqlDiagnosticsService
    {
        public static List<BufferDiagnostic> Compute(ITextBuffer buffer, ITextDocumentFactoryService documents, ITextSnapshot snapshot, int start, int end)
        {
            var result = new List<BufferDiagnostic>();
            var options = SqlToolsOptions.Current;
            if (!options.EnableDiagnostics && !options.EnableValueChecks && !options.EnableSyntaxChecks) return result;

            string directory = DocumentPaths.GetDirectory(documents, buffer);
            var schema = SqlSchemaService.Instance.GetSchema(directory);
            bool haveSchema = schema != null && schema.Tables.Count > 0;

            var holeSettings = SqlToolsOptions.GetHoleChecks();
            var diagnosticOptions = SqlToolsOptions.GetDiagnosticOptions();
            var aliases = SqlToolsOptions.GetDatabaseAliases();

            var regions = SqlDocumentModel.For(buffer).GetRegions(snapshot, start, end);
            var seen = new HashSet<SqlRegion>();

            foreach (var region in regions.ActiveIntersecting(start, end))
            {
                if (!seen.Add(region)) continue;
                // Keyword-soup strings picked up only by "Loose" detection are too uncertain to underline.
                if (region.Tier == DetectionTier.Content && !ContentHeuristics.StartsLikeStatement(region.Text.Text, region.Tokens)) continue;

                var model = SqlModelBuilder.Build(region.Text.Text, region.Tokens, region.Text.RawQuotes, region.Text.Holes, aliases);
                var found = new List<SqlDiagnostic>();

                if (options.EnableDiagnostics && haveSchema)
                {
                    found.AddRange(SqlDiagnosticsEngine.Check(model, schema, diagnosticOptions));

                    if (options.CheckResultClasses && region.ResultType != null)
                    {
                        var properties = ResultClassIndex.Instance.GetProperties(directory, region.ResultType);
                        found.AddRange(SqlResultMapping.Check(model, schema, region.ResultType, properties));
                    }
                }

                // Value checks work without a schema too (unwrapped values); the type check needs one.
                found.AddRange(SqlHoleChecks.Check(model, haveSchema ? schema : null, holeSettings));
                // T-SQL syntax needs no schema at all
                if (options.EnableSyntaxChecks) found.AddRange(SqlSyntaxChecker.Check(model));
                foreach (var d in found)
                {
                    var span = ToBuffer(region, d.BufferStart, d.BufferLength, d.Start, d.Length, d.BufferStart >= 0, snapshot);
                    if (span == null || span.Value.End < start || span.Value.Start > end) continue;

                    var item = new BufferDiagnostic { Span = span.Value, Message = d.Message, Region = region, IsSyntax = d.IsSyntax };
                    foreach (var fix in d.Fixes)
                    {
                        var fixSpan = ToBuffer(region, fix.Start, fix.Length, fix.Start, fix.Length, fix.InBuffer, snapshot, allowEmpty: true);
                        if (fixSpan != null)
                            item.Fixes.Add(new BufferFix { Title = fix.Title, Span = fixSpan.Value, Text = fix.Text, AddProperty = fix.AddProperty });
                    }
                    result.Add(item);
                }
            }
            return result;
        }

        private static Span? ToBuffer(SqlRegion region, int bufferStart, int bufferLength, int virtualStart, int virtualLength, bool inBuffer, ITextSnapshot snapshot, bool allowEmpty = false)
        {
            int s, l;
            if (inBuffer) { s = bufferStart; l = bufferLength; }
            else if (!region.Text.TryGetBufferRange(virtualStart, virtualLength, out s, out l)) return null;

            if (s < 0 || (l <= 0 && !(allowEmpty && l == 0)) || s + l > snapshot.Length) return null;
            return new Span(s, l);
        }
    }
}
