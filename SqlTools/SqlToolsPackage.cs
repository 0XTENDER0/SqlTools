using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;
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
    /// Hosts the options page and the "Refresh SQL Tools schema" command. The editor features themselves
    /// (classifier, completion, squiggles, hover) are MEF components and don't depend on this class.
    /// </summary>
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [Guid(PackageGuidString)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideOptionPage(typeof(SqlToolsOptionPageGrid), "Sql Tools ++", "General", 0, 0, true)]
    [ProvideAutoLoad(VSConstants.UICONTEXT.NoSolution_string, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideAutoLoad(VSConstants.UICONTEXT.SolutionExists_string, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideService((typeof(SqlToolsPackage)), IsAsyncQueryable = true)]
    public sealed class SqlToolsPackage : AsyncPackage
    {
        /// <summary>SqlToolsPackage GUID string.</summary>
        public const string PackageGuidString = "60a3d331-7e46-46fe-b952-c0c02f3cceb3";

        /// <summary>Command set GUID (must match SqlToolsPackage.vsct).</summary>
        public static readonly Guid CommandSetGuid = new("4b1c9ced-6ce8-4776-b55b-c2067285b486");
        public const int RefreshSchemaCommandId = 0x0100;
        public const int CreateDbIniCommandId = 0x0101;

        public SqlToolsPackage()
        {
        }

        #region Package Members

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            this.AddService(typeof(SqlToolsPackage), CreateSqlToolsPackageServiceAsync, true);

            await this.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            // Make the saved options available to the editor components (they run without a package reference).
            SqlToolsOptions.Attach((SqlToolsOptionPageGrid)GetDialogPage(typeof(SqlToolsOptionPageGrid)));

            // db.ini problems go to the Output pane and the status bar; start listening before the first read
            ConnectionProblemReporter.Start();

            if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands)
            {
                var id = new CommandID(CommandSetGuid, RefreshSchemaCommandId);
                commands.AddCommand(new MenuCommand(OnRefreshSchema, id));
                commands.AddCommand(new MenuCommand(OnCreateDbIni, new CommandID(CommandSetGuid, CreateDbIniCommandId)));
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
