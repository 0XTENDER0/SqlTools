using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;
using SqlTools.Commands;
using SqlTools.Detection;
using SqlTools.Dialogs;
using SqlTools.Logging;
using SqlTools.Options;
using SqlTools.Parsing;
using SqlTools.Schema;
using System;
using System.ComponentModel.Design;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Task = System.Threading.Tasks.Task;

namespace SqlTools
{
    /// <summary>
    /// Hosts the options (Visual Studio 2026 settings page, plus the old options page until U3) and the Tools-menu commands. The editor features themselves
    /// (classifier, completion, squiggles, hover) are MEF components and don't depend on this class.
    /// </summary>
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [Guid(PackageGuidString)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideSettingsManifest(PackageRelativeManifestFile = @"UnifiedSettings\sqlToolsPlusPlus.registration.json")]
    [ProvideOptionPage(typeof(SqlToolsOptionPageGrid), "Sql Tools ++", "General", 0, 0, true)]
    [ProvideAutoLoad(VSConstants.UICONTEXT.NoSolution_string, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideAutoLoad(VSConstants.UICONTEXT.SolutionExists_string, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideService((typeof(SqlToolsPackage)), IsAsyncQueryable = true)]
    public sealed class SqlToolsPackage : AsyncPackage
    {
        /// <summary>SqlToolsPackage GUID string.</summary>
        public const string PackageGuidString = "60a3d331-7e46-46fe-b952-c0c02f3cceb3";

        // VS exposes this service by GUID but does not publish its marker interface in the SDK.
        [Guid("e3684f31-344e-42ea-9047-b620fdc7ac25")]
        private interface SVsUnifiedSettingsManager
        {
        }

        /// <summary>Command set GUID (must match SqlToolsPackage.vsct).</summary>
        public static readonly Guid CommandSetGuid = new("4b1c9ced-6ce8-4776-b55b-c2067285b486");
        public const int RefreshSchemaCommandId = 0x0100;
        public const int CreateDbIniCommandId = 0x0101;
        public const int FindUsagesCommandId = 0x0102;
        public const int CompareSchemaCommandId = 0x0103;

        public SqlToolsPackage()
        {
        }

        #region Package Members

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            this.AddService(typeof(SqlToolsPackage), CreateSqlToolsPackageServiceAsync, true);

            await this.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            // Make the saved options available to the editor components (they run without a package reference).
            // The Visual Studio 2026 settings page (Unified Settings) is the master; the old page object is what the code reads,
            // so it is brought in line with it first (and the first start after an update copies the old values over).
            var page = (SqlToolsOptionPageGrid)GetDialogPage(typeof(SqlToolsOptionPageGrid));
            UnifiedSettingsBridge bridge = null;
            try
            {
                var manager = await GetServiceAsync(typeof(SVsUnifiedSettingsManager)) as Microsoft.VisualStudio.Utilities.UnifiedSettings.ISettingsManager;   // full name: Settings also has an ISettingsManager
                bridge = UnifiedSettingsBridge.TryCreate(manager, page);
            }
            catch (Exception ex)
            {
                SqlToolsLog.Warn("The Visual Studio settings page is not available: " + ex.Message);
            }
            SqlToolsOptions.Attach(page, bridge);

            // db.ini problems go to the Output pane and the status bar; start listening before the first read
            ConnectionProblemReporter.Start();

            if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands)
            {
                var id = new CommandID(CommandSetGuid, RefreshSchemaCommandId);
                commands.AddCommand(new MenuCommand(OnRefreshSchema, id));
                commands.AddCommand(new MenuCommand(OnCreateDbIni, new CommandID(CommandSetGuid, CreateDbIniCommandId)));
                commands.AddCommand(new MenuCommand(OnFindUsages, new CommandID(CommandSetGuid, FindUsagesCommandId)));
                commands.AddCommand(new MenuCommand(OnCompareSchema, new CommandID(CommandSetGuid, CompareSchemaCommandId)));
            }

            // Read db.ini now (in the background) so a problem shows up at startup, not at the first edit.
            string folder = SqlToolsOptions.Current.ConnectionIniFolder;
            if (!string.IsNullOrWhiteSpace(folder))
            {
                _ = SqlSchemaService.Instance;      // make sure it listens to db.ini changes
                ConnectionIniReader.Read(folder);
            }
        }

        private Task<object> CreateSqlToolsPackageServiceAsync(IAsyncServiceContainer container, CancellationToken cancellationToken, Type serviceType)
        {
            return Task.FromResult((object)this);
        }

        private void OnRefreshSchema(object sender, EventArgs e)
        {
            JoinableTaskFactory.RunAsync(async () =>
            {
                string message = await SqlSchemaService.Instance.RefreshAsync();
                SqlToolsLog.Info("Refresh schema:\n" + message);
                await JoinableTaskFactory.SwitchToMainThreadAsync();
                VsShellUtilities.ShowMessageBox(this, message, "SQL Tools",
                    OLEMSGICON.OLEMSGICON_INFO, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
            });
        }

        // ------------------------------------------------------------------------- Find usages / schema drift

        private static string _lastFindText = "";

        /// <summary>The folder the searches cover: the solution folder (the one with the .sln), or null without a solution.</summary>
        private string SolutionFolder()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (GetService(typeof(SVsSolution)) is IVsSolution solution &&
                solution.GetSolutionInfo(out string dir, out _, out _) == VSConstants.S_OK && !string.IsNullOrEmpty(dir))
                return ResultClassIndex.FindRoot(dir);
            return null;
        }

        private bool ShowModal(Form form)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var shell = GetService(typeof(SVsUIShell)) as IVsUIShell;
            IntPtr owner = IntPtr.Zero;
            shell?.GetDialogOwnerHwnd(out owner);
            shell?.EnableModeless(0);
            try { return form.ShowDialog(new WindowHandle(owner)) == DialogResult.OK; }
            finally { shell?.EnableModeless(1); }
        }

        private void OnFindUsages(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                string root = SolutionFolder();
                if (root == null)
                {
                    ShowMessage("Open a solution first: the search covers the .cs files in the solution folder.", OLEMSGICON.OLEMSGICON_INFO);
                    return;
                }

                string text;
                using (var dialog = new PromptDialog("Find SQL usages", "Table or column to look for, for example  dbo.Users  or  Users.Email:", _lastFindText))
                {
                    if (!ShowModal(dialog)) return;
                    text = dialog.Value;
                }
                _lastFindText = text;

                var schema = SqlSchemaService.Instance.GetSchema(root);
                if (!UsageTarget.TryParse(text, schema, out var table, out var column, out string error))
                {
                    ShowMessage(error, OLEMSGICON.OLEMSGICON_INFO);
                    return;
                }
                SqlUsageCommands.StartFind(root, root, table, column);
            }
            catch (Exception ex)
            {
                SqlToolsLog.Error("Find SQL usages failed: " + ex.Message);
                ShowMessage("Could not start the search:\n\n" + ex.Message, OLEMSGICON.OLEMSGICON_WARNING);
            }
        }

        private void OnCompareSchema(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string root = SolutionFolder();
            if (root == null)
            {
                ShowMessage("Open a solution first: the report looks for the changed tables and columns in the .cs files of the solution folder.", OLEMSGICON.OLEMSGICON_INFO);
                return;
            }

            JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    string[] cache = await SqlSchemaService.Instance.GetCacheFilesAsync();     // reads db.ini: off the UI thread
                    await JoinableTaskFactory.SwitchToMainThreadAsync();

                    string baseline, current;
                    using (var dialog = new SchemaCompareDialog(SqlSchemaService.FindSchemaFile(root), cache[1], root))
                    {
                        if (!ShowModal(dialog)) return;
                        baseline = dialog.BaselinePath;
                        current = dialog.CurrentPath;
                    }
                    SqlUsageCommands.StartCompare(root, baseline, current);
                }
                catch (Exception ex)
                {
                    SqlToolsLog.Error("Schema comparison failed: " + ex.Message);
                }
            });
        }

        // ------------------------------------------------------------------------- Create db.ini

        private void OnCreateDbIni(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                string folder;
                NewIniConnection connection;
                var shell = GetService(typeof(SVsUIShell)) as IVsUIShell;
                IntPtr owner = IntPtr.Zero;
                shell?.GetDialogOwnerHwnd(out owner);
                shell?.EnableModeless(0);
                try
                {
                    using (var dialog = new CreateDbIniDialog(SqlToolsOptions.Current.ConnectionIniFolder))
                    {
                        if (dialog.ShowDialog(new WindowHandle(owner)) != DialogResult.OK) return;
                        folder = dialog.Folder;
                        connection = dialog.Connection;
                    }
                }
                finally { shell?.EnableModeless(1); }

                JoinableTaskFactory.RunAsync(() => SaveDbIniAsync(folder, connection));
            }
            catch (Exception ex)
            {
                SqlToolsLog.Error("Create db.ini failed: " + ex.Message);
                ShowMessage("Could not create the db.ini:\n\n" + ex.Message, OLEMSGICON.OLEMSGICON_WARNING);
            }
        }

        private async Task SaveDbIniAsync(string folder, NewIniConnection connection)
        {
            try
            {
                await TaskScheduler.Default;                // the folder may be a network share
                string path = ConnectionIniFile.PathFor(folder, connection.Name);
                bool exists = File.Exists(path);

                bool overwrite = false;
                if (exists)
                {
                    await JoinableTaskFactory.SwitchToMainThreadAsync();
                    var answer = MessageBox.Show(path + " already exists.\n\nReplace it?", "Create SQL Tools db.ini",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                    if (answer != DialogResult.Yes) return;
                    overwrite = true;
                    await TaskScheduler.Default;
                }

                bool saved = ConnectionIniFile.TrySave(folder, connection, overwrite, out string written, out string error);
                connection.Password = null;
                if (!saved)
                {
                    SqlToolsLog.Error("Create db.ini failed: " + error);
                    await JoinableTaskFactory.SwitchToMainThreadAsync();
                    ShowMessage("Could not create the db.ini:\n\n" + error, OLEMSGICON.OLEMSGICON_WARNING);
                    return;
                }

                SqlToolsLog.Info("Created " + written + " (" + connection.Server + " / " + connection.Database +
                                 (connection.User.Length == 0 ? ", Windows authentication" : ", user " + connection.User + ", password encrypted with DPAPI, " + (connection.CurrentUserOnly ? "current user only" : "machine scope")) + ").");

                await JoinableTaskFactory.SwitchToMainThreadAsync();
                var page = (SqlToolsOptionPageGrid)GetDialogPage(typeof(SqlToolsOptionPageGrid));
                bool alreadyUsed = string.Equals((page.ConnectionIniFolder ?? "").Trim().TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                string prefix = "Created " + written + ".\n\n";

                if (!alreadyUsed)
                {
                    var use = MessageBox.Show(prefix + "Use this folder as the 'Connection folder (db.ini)' in the options and load the schema now?",
                        "Create SQL Tools db.ini", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (use != DialogResult.Yes) return;
                    page.ConnectionIniFolder = folder;
                    page.SaveSettingsToStorage();
                    SqlToolsOptions.PushToUnifiedSettings(page, nameof(SqlToolsOptionPageGrid.ConnectionIniFolder));
                    page.ApplyChanges();
                    prefix = "";
                }
                else
                {
                    ConnectionIniReader.Invalidate();
                }

                string message = await SqlSchemaService.Instance.RefreshAsync();
                SqlToolsLog.Info("Refresh schema:\n" + message);
                await JoinableTaskFactory.SwitchToMainThreadAsync();
                ShowMessage(prefix + message, OLEMSGICON.OLEMSGICON_INFO);
            }
            catch (Exception ex)
            {
                SqlToolsLog.Error("Create db.ini failed: " + ex.Message);
                await JoinableTaskFactory.SwitchToMainThreadAsync();
                ShowMessage("Could not create the db.ini:\n\n" + ex.Message, OLEMSGICON.OLEMSGICON_WARNING);
            }
        }

        private void ShowMessage(string text, OLEMSGICON icon)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            VsShellUtilities.ShowMessageBox(this, text, "SQL Tools", icon, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
        }

        private sealed class WindowHandle : IWin32Window
        {
            public WindowHandle(IntPtr handle) { Handle = handle; }
            public IntPtr Handle { get; }
        }

        #endregion
    }
}
