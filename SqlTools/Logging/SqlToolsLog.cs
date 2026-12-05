using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.Collections.Concurrent;
using System.Threading;

namespace SqlTools.Logging
{
    /// <summary>
    /// Writes to the "Sql Tools ++" pane of the Output window and to the status bar. Safe to call from any thread and
    /// never throws: the work is queued and done on the UI thread, in order. Never log connection strings or passwords.
    /// </summary>
    internal static class SqlToolsLog
    {
        public const string PaneName = "Sql Tools ++";
        private static readonly Guid PaneGuid = new Guid("0d2f6c4e-8a53-4c1d-9b7a-3e51f0a7c2b9");

        private sealed class Entry { public string Text; public bool Activate; public string Status; }

        private static readonly ConcurrentQueue<Entry> Queue = new ConcurrentQueue<Entry>();
        private static int _draining;
        private const int MaxQueued = 500;

        public static void Info(string message) => Write("info", message, false);
        public static void Warn(string message) => Write("warning", message, true);
        public static void Error(string message) => Write("error", message, true);

        /// <summary>
        /// Writes text as it is (no time stamp, no level), so lines like "C:\path\File.cs(12,5): text" stay double-clickable
        /// in the Output window. Brings the pane to the front.
        /// </summary>
        public static void Raw(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (!text.EndsWith("\n", StringComparison.Ordinal)) text += Environment.NewLine;
            Enqueue(new Entry { Text = text, Activate = true });
        }

        /// <summary>Shows a short text in the status bar (Visual Studio may replace it soon after; the Output pane keeps the details).</summary>
        public static void Status(string text)
        {
            Enqueue(new Entry { Status = text });
        }

        private static void Write(string level, string message, bool activate)
        {
            if (string.IsNullOrEmpty(message)) return;
            var sb = new System.Text.StringBuilder();
            string stamp = DateTime.Now.ToString("HH:mm:ss");
            foreach (var line in message.Replace("\r\n", "\n").Split('\n'))
                if (line.Trim().Length > 0)
                    sb.Append('[').Append(stamp).Append("] ").Append(level).Append(": ").AppendLine(line.TrimEnd());
            if (sb.Length == 0) return;
            Enqueue(new Entry { Text = sb.ToString(), Activate = activate });
        }

        private static void Enqueue(Entry entry)
        {
            try
            {
                if (Queue.Count < MaxQueued) Queue.Enqueue(entry);
                if (Interlocked.Exchange(ref _draining, 1) == 0) StartDrain();
            }
            catch (Exception) { /* logging must never break the editor */ }
        }

        private static void StartDrain()
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    IVsOutputWindowPane pane = null;
                    IVsStatusbar bar = null;
                    while (Queue.TryDequeue(out var entry))
                    {
                        try
                        {
                            if (entry.Text != null)
                            {
                                pane = pane ?? GetPane();
                                if (pane != null)
                                {
                                    pane.OutputStringThreadSafe(entry.Text);
                                    if (entry.Activate) pane.Activate();
                                }
                            }
                            if (entry.Status != null)
                            {
                                bar = bar ?? Package.GetGlobalService(typeof(SVsStatusbar)) as IVsStatusbar;
                                bar?.SetText(entry.Status);
                            }
                        }
                        catch (Exception) { }
                    }
                }
                catch (Exception) { }
                finally
                {
                    Volatile.Write(ref _draining, 0);
                    // something may have been queued between the last TryDequeue and the reset
                    if (!Queue.IsEmpty && Interlocked.Exchange(ref _draining, 1) == 0) StartDrain();
                }
            });
        }

        private static IVsOutputWindowPane GetPane()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var output = Package.GetGlobalService(typeof(SVsOutputWindow)) as IVsOutputWindow;
            if (output == null) return null;

            Guid id = PaneGuid;
            if (output.GetPane(ref id, out var pane) != 0 || pane == null)
            {
                output.CreatePane(ref id, PaneName, 1, 0);
                output.GetPane(ref id, out pane);
            }
            return pane;
        }
    }
}
