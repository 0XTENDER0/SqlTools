using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Utilities.UnifiedSettings;
using SqlTools.Logging;
using System;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using ISettingsManager = Microsoft.VisualStudio.Utilities.UnifiedSettings.ISettingsManager;

namespace SqlTools.Options
{
    /// <summary>
    /// Connects the Visual Studio 2026 settings page (Unified Settings, see UnifiedSettings/sqlToolsPlusPlus.registration.json)
    /// to <see cref="SqlToolsOptionPageGrid"/>, the object the rest of the code reads through <see cref="SqlToolsOptions"/>.
    ///
    /// * The Unified Settings store is the master. When it changes, the matching properties of the page object are updated
    ///   and the usual "options applied" work runs (<c>ApplyChanges</c>), exactly as if the old dialog had been closed with OK.
    /// * The old DialogPage stays registered until the new page is verified (TODO U3). It is kept as a mirror: what is applied
    ///   in it is pushed here, and what changes here is saved into it, so neither can undo the other.
    /// * Everything is read and written as text (see <see cref="UnifiedSettingValues"/>), the way Roslyn's persister does it.
    ///
    /// Which property belongs to which setting is decided by <see cref="UnifiedSettingIds"/>, the same rules that generate the
    /// registration file, so the two cannot disagree. Nothing in here may throw into Visual Studio: a failure is logged and the
    /// extension simply keeps working with the values it has.
    /// </summary>
    internal sealed class UnifiedSettingsBridge
    {
        /// <summary>Marks our own writes, so the change notification they cause is ignored.</summary>
        private static readonly Guid OwnWrites = new Guid("0f3d6a52-8b1e-4c5b-9a43-5d7f1c2e8b60");
        private const string WriterName = "Sql Tools ++";

        private sealed class Binding
        {
            public PropertyInfo Property;
            public string Id;
            public object Default;
        }

        private readonly ISettingsManager _manager;
        private readonly SqlToolsOptionPageGrid _page;
        private readonly Binding[] _bindings;
        private object _subscription;       // kept alive for the lifetime of the package

        private UnifiedSettingsBridge(ISettingsManager manager, SqlToolsOptionPageGrid page, Binding[] bindings)
        {
            _manager = manager;
            _page = page;
            _bindings = bindings;
        }

        /// <summary>
        /// Brings the page object and the settings store in line (once, at start) and starts listening for changes.
        /// Returns null when the Unified Settings service is not there; the old page then keeps working on its own.
        /// Call on the UI thread.
        /// </summary>
        public static UnifiedSettingsBridge TryCreate(ISettingsManager manager, SqlToolsOptionPageGrid page)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (manager == null || page == null)
            {
                SqlToolsLog.Warn("The Visual Studio settings service was not found; options are read from the old options page only.");
                return null;
            }
            try
            {
                var defaults = new SqlToolsOptionPageGrid();
                var bindings = typeof(SqlToolsOptionPageGrid)
                    .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .Select(p => new { Property = p, Category = p.GetCustomAttribute<CategoryAttribute>()?.Category })
                    .Where(x => x.Category != null && x.Property.CanRead && x.Property.CanWrite)
                    .Select(x => new Binding { Property = x.Property, Id = UnifiedSettingIds.Moniker(x.Category, x.Property.Name), Default = x.Property.GetValue(defaults) })
                    .Where(b => b.Id != null)
                    .ToArray();

                var bridge = new UnifiedSettingsBridge(manager, page, bindings);
                bridge.Reconcile();
                bridge._subscription = manager.GetReader().SubscribeToChanges(bridge.OnChanged, UnifiedSettingIds.Root + ".*");
                return bridge;
            }
            catch (Exception ex)
            {
                SqlToolsLog.Warn("Could not connect to the Visual Studio settings page: " + ex.Message);
                return null;
            }
        }

        // ------------------------------------------------------------------------------------------------ start-up

        /// <summary>
        /// A value equal to its default counts as "not set". Per option:
        /// same on both sides: nothing to do.
        /// settings store untouched (default) but the old page has a value: first start after the update, or the old page was
        /// changed while the new one was not loaded: copy the old value over (this is the migration).
        /// otherwise the settings store wins and the old page is updated to match.
        /// </summary>
        private void Reconcile()
        {
            bool savedLegacy = false;
            foreach (var b in _bindings)
            {
                try
                {
                    object legacy = b.Property.GetValue(_page);
                    if (!TryRead(b, out object current)) continue;      // cannot read: leave both sides alone
                    if (Equals(current, legacy)) continue;

                    if (Equals(current, b.Default)) Write(b, legacy);
                    else { b.Property.SetValue(_page, current); savedLegacy = true; }
                }
                catch (Exception ex) { SqlToolsLog.Warn("Setting " + b.Id + " was skipped: " + ex.Message); }
            }
            Commit();
            if (savedLegacy) SaveLegacy();
        }

        // ------------------------------------------------------------------------------------------------ settings store -> page object

        private void OnChanged(SettingsUpdate update)
        {
            if (update == null || update.EventSource == OwnWrites) return;
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    if (!LoadAll()) return;
                    SaveLegacy();
                    _page.ApplyChanges();
                }
                catch (Exception ex) { SqlToolsLog.Warn("Applying the changed settings failed: " + ex.Message); }
            });
        }

        /// <summary>Copies every value from the settings store into the page object. True when something changed.</summary>
        private bool LoadAll()
        {
            bool changed = false;
            foreach (var b in _bindings)
            {
                if (!TryRead(b, out object value)) continue;
                if (Equals(value, b.Property.GetValue(_page))) continue;
                b.Property.SetValue(_page, value);
                changed = true;
            }
            return changed;
        }

        // ------------------------------------------------------------------------------------------------ page object -> settings store

        /// <summary>
        /// Copies values of the page object to the settings store: the named properties, or all of them. Only values that
        /// differ are written, so a default is not written into the user's settings file.
        /// </summary>
        public void Push(params string[] propertyNames)
        {
            try
            {
                foreach (var b in _bindings)
                {
                    if (propertyNames != null && propertyNames.Length > 0 && !propertyNames.Contains(b.Property.Name)) continue;
                    object value = b.Property.GetValue(_page);
                    if (TryRead(b, out object current) && Equals(current, value)) continue;
                    Write(b, value);
                }
                Commit();
            }
            catch (Exception ex) { SqlToolsLog.Warn("Could not save the options to the Visual Studio settings: " + ex.Message); }
        }

        private ISettingsWriter _writer;

        private void Write(Binding b, object value)
        {
            _writer = _writer ?? _manager.GetWriter(WriterName, OwnWrites);
            _writer.EnqueueChange(b.Id, UnifiedSettingValues.Format(value));
        }

        private void Commit()
        {
            var writer = _writer;
            _writer = null;
            writer?.RequestCommit(WriterName);
        }

        // ------------------------------------------------------------------------------------------------ helpers

        private bool TryRead(Binding b, out object value)
        {
            value = null;
            try
            {
                var r = _manager.GetReader().GetValue<string>(b.Id, SettingReadOptions.NoRequirements);
                return r != null && r.Outcome == SettingRetrievalOutcome.Success && r.Value != null &&
                       UnifiedSettingValues.TryParse(b.Property.PropertyType, r.Value, out value);
            }
            catch (Exception) { return false; }
        }

        /// <summary>Saves the page object into the old page's own storage, so the old page shows the same values.</summary>
        private void SaveLegacy()
        {
            try { _page.SaveSettingsToStorage(); }
            catch (Exception ex) { SqlToolsLog.Warn("Could not update the old options page: " + ex.Message); }
        }
    }
}
