using SqlTools.Options;
using SqlTools.Schema;
using System;
using System.Threading;

namespace SqlTools.Logging
{
    /// <summary>
    /// Makes db.ini problems visible: whenever the reader finds a different problem than before, it is written to the
    /// Output pane and a short note goes to the status bar. Also says what happens instead (fallback to the connection
    /// string option, or no schema), which used to be silent.
    /// </summary>
    internal static class ConnectionProblemReporter
    {
        private static int _started;
        private static bool _problemShown;

        public static void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) return;
            ConnectionIniReader.ProblemChanged += OnProblemChanged;
        }

        private static void OnProblemChanged(string problem, int usable)
        {
            try
            {
                if (problem == null)
                {
                    if (_problemShown)
                    {
                        _problemShown = false;
                        SqlToolsLog.Info("db.ini: no problems any more (" + usable + " connection(s) found).");
                        SqlToolsLog.Status("Sql Tools ++: db.ini is fine now.");
                    }
                    return;
                }

                _problemShown = true;
                string effect;
                if (usable > 0)
                    effect = "The other db.ini file(s) are used (" + usable + " connection(s)); the file(s) above are ignored.";
                else if (!string.IsNullOrWhiteSpace(SqlToolsOptions.Current.ConnectionString))
                    effect = "Nothing usable in the folder: the 'Connection string' option is used instead.";
                else
                    effect = "Nothing usable in the folder and no 'Connection string' option: there is no database schema (only a sqltools.schema.json would still work).";

                SqlToolsLog.Warn("db.ini problem in \"" + SqlToolsOptions.Current.ConnectionIniFolder + "\":\n" + problem + "\n" + effect);
                SqlToolsLog.Status("Sql Tools ++: problem with db.ini, see Output window > " + SqlToolsLog.PaneName);
            }
            catch (Exception) { /* never throw into the reader */ }
        }
    }
}
