using Microsoft.VisualStudio.Shell;
using SqlTools.Detection;
using SqlTools.Logging;
using SqlTools.Options;
using SqlTools.Parsing;
using SqlTools.Schema;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Task = System.Threading.Tasks.Task;

namespace SqlTools.Commands
{
    /// <summary>
    /// "Where is this table/column used?" and the schema drift report. Both read the .cs files of the solution folder in the
    /// background and write the result to the Sql Tools ++ pane of the Output window, as "file(line,col): text" lines that
    /// open the file when double-clicked. Never throws.
    /// </summary>
    internal static class SqlUsageCommands
    {
        public static void StartFind(string root, string directory, TableName table, string column)
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    string display = string.IsNullOrEmpty(column) ? table.Display : table.Display + "." + column;
                    SqlToolsLog.Status("Sql Tools ++: searching SQL strings for " + display + "...");

                    var detection = SqlToolsOptions.GetDetection();
                    var aliases = SqlToolsOptions.GetDatabaseAliases();
                    int key = SqlToolsOptions.Version;
                    var schema = SqlSchemaService.Instance.GetSchema(directory ?? root);

                    string report = await Task.Run(() =>
                    {
                        var snapshot = SqlUsageIndex.GetSnapshot(root, detection, aliases, key, CancellationToken.None,
                            n => SqlToolsLog.Status("Sql Tools ++: " + n + " files read..."));
                        var matches = SqlUsageQuery.Find(snapshot.Entries, schema, table, column);
                        string notes = IndexNote(snapshot) + (schema == null ? " No schema is loaded, so a bare column name used next to several tables is marked '?'." : "");
                        return UsageReport.FormatUsages(display, matches, snapshot.FilesScanned, snapshot.Truncated, notes);
                    }).ConfigureAwait(false);

                    SqlToolsLog.Raw(report);
                    SqlToolsLog.Status("Sql Tools ++: search for " + display + " finished, see the Output window.");
                }
                catch (Exception ex) { SqlToolsLog.Error("Find SQL usages failed: " + ex.Message); }
            });
        }

        /// <summary>Compares a baseline schema file with the live database (<paramref name="currentPath"/> null) or another file.</summary>
        public static void StartCompare(string root, string baselinePath, string currentPath)
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    SqlToolsLog.Status("Sql Tools ++: comparing schemas...");
                    var detection = SqlToolsOptions.GetDetection();
                    var aliases = SqlToolsOptions.GetDatabaseAliases();
                    int key = SqlToolsOptions.Version;

                    var baseline = await Task.Run(() => DbSchema.FromJson(File.ReadAllText(baselinePath), baselinePath)).ConfigureAwait(false);
                    DbSchema current;
                    string currentName;
                    if (currentPath == null)
                    {
                        current = await SqlSchemaService.Instance.LoadLiveNowAsync().ConfigureAwait(false);
                        currentName = "live database, read " + DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                    }
                    else
                    {
                        current = await Task.Run(() => DbSchema.FromJson(File.ReadAllText(currentPath), currentPath)).ConfigureAwait(false);
                        currentName = Path.GetFileName(currentPath);
                    }

                    string report = await Task.Run(() =>
                    {
                        var changes = SchemaDiff.Compute(baseline, current);
                        UsageSnapshot snapshot = null;
                        if (changes.Exists(c => c.HasUsages))
                            snapshot = SqlUsageIndex.GetSnapshot(root, detection, aliases, key, CancellationToken.None,
                                n => SqlToolsLog.Status("Sql Tools ++: " + n + " files read..."));

                        string text = DriftReport.Format(Path.GetFileName(baselinePath), currentName, baseline, changes,
                            snapshot?.Entries ?? new List<SqlStringEntry>(), snapshot?.FilesScanned ?? 0, snapshot?.Truncated ?? false);
                        return snapshot == null ? text : text + IndexNote(snapshot) + Environment.NewLine;
                    }).ConfigureAwait(false);

                    SqlToolsLog.Raw(report);
                    SqlToolsLog.Status("Sql Tools ++: schema comparison finished, see the Output window.");
                }
                catch (Exception ex) { SqlToolsLog.Error("Schema comparison failed: " + ex.Message); }
            });
        }

        private static string IndexNote(UsageSnapshot s) =>
            "Index: " + s.Entries.Count + " SQL strings; " + s.FilesParsed + " files read, " + (s.FilesScanned - s.FilesParsed - s.FilesFailed) + " reused, " +
            (s.FilesFailed > 0 ? s.FilesFailed + " unreadable, " : "") + s.Took.TotalSeconds.ToString("0.0") + " s.";
    }
}
