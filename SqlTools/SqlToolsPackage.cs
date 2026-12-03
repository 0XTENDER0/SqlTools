using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using SqlTools.Options;
using SqlTools.Schema;
using System;
using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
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

            if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands)
            {
                var id = new CommandID(CommandSetGuid, RefreshSchemaCommandId);
                commands.AddCommand(new MenuCommand(OnRefreshSchema, id));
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
                await JoinableTaskFactory.SwitchToMainThreadAsync();
                VsShellUtilities.ShowMessageBox(this, message, "SQL Tools",
                    OLEMSGICON.OLEMSGICON_INFO, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
            });
        }

        #endregion
    }
}
