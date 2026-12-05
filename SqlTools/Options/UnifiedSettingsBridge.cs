using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Utilities.UnifiedSettings;
using SqlTools.Logging;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using ISettingsManager = Microsoft.VisualStudio.Utilities.UnifiedSettings.ISettingsManager;

namespace SqlTools.Options
{
    /// <summary>
    /// <para>
    /// Connects the Visual Studio 2026 settings page (Unified Settings, see UnifiedSettings/sqlToolsPlusPlus.registration.json)
    /// to <see cref="SqlToolsOptionPageGrid"/>, the object the rest of the code reads through <see cref="SqlToolsOptions"/>.
    /// </para>
    /// <para>
    /// * The Unified Settings store is the only master. When it changes, the matching properties of the options object are updated
    ///   and the usual "options applied" work runs (<c>ApplyChanges</c>).
    /// * The old DialogPage is gone. Its values are read once, at the first start (<see cref="LegacyOptions"/>), and can be imported
    ///   again with a command from an older Visual Studio.
    /// * Everything is read and written as text (see <see cref="UnifiedSettingValues"/>), the way Roslyn's persister does it.
    /// </para>
    /// <para>
    /// Which property belongs to which setting is decided by <see cref="UnifiedSettingIds"/>, the same rules that generate the
    /// registration file, so the two cannot disagree. Nothing in here may throw into Visual Studio: a failure is logged and the
    /// extension simply keeps working with the values it has.
    /// </para>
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
            public LegacyOptions.Option Option;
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
        /// True when the one-time copy of the old options page's values was done completely (every setting could be read). Only then
        /// may the caller mark the old registry key as migrated; otherwise the copy is tried again at the next start.
        /// </summary>
        public bool LegacyMigrationComplete { get; private set; }

        /// <summary>
        /// Loads the stored values into the options object (once, at start) and starts listening for changes. <paramref name="legacy"/>
        /// holds the values of the old options page that were not migrated yet (registry value name to value), or null.
        /// Returns null when the Unified Settings service is not there; the options then stay at their defaults.
        /// Call on the UI thread.
        /// </summary>
        public static UnifiedSettingsBridge TryCreate(ISettingsManager manager, SqlToolsOptionPageGrid page, IReadOnlyDictionary<string, object> legacy = null)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (manager == null || page == null)
            {
                SqlToolsLog.Warn("The Visual Studio settings service was not found; the extension runs with its default options.");
                return null;
            }
            try
            {
                var defaults = new SqlToolsOptionPageGrid();
                var bindings = typeof(SqlToolsOptionPageGrid)
                    .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .Select(p => new { Property = p, Category = p.GetCustomAttribute<CategoryAttribute>()?.Category })
                    .Where(x => x.Category != null && x.Property.CanRead && x.Property.CanWrite)
                    .Select(x =>
                    {
                        object def = x.Property.GetValue(defaults);
                        return new Binding
                        {
                            Property = x.Property,
                            Id = UnifiedSettingIds.Moniker(x.Category, x.Property.Name),
                            Default = def,
                            Option = new LegacyOptions.Option(x.Property.Name, x.Property.PropertyType, def)
                        };
                    })
                    .Where(b => b.Id != null)
                    .ToArray();

                var bridge = new UnifiedSettingsBridge(manager, page, bindings);
                bridge.LegacyMigrationComplete = bridge.Reconcile(legacy);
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
        /// the settings store has a value: it is loaded into the options object (the store is the master);
        /// the store has none (default) but the old options page left one in the registry: it is copied into the store and the
        /// options object (this is the migration); otherwise the default stays.
        /// Returns false when some setting could not be read or copied, so the old key is not marked as migrated.
        /// </summary>
        private bool Reconcile(IReadOnlyDictionary<string, object> legacy)
        {
            bool complete = true;
            var old = LegacyOptions.Importable(_bindings.Select(b => b.Option), legacy);
            foreach (var b in _bindings)
            {
                try
                {
                    bool hasOld = old.TryGetValue(b.Property.Name, out object oldValue);
                    var read = Read(b, out object current);
                    if (read != ReadResult.Value)
                    {
                        // Unavailable: do not write over what may be there, use the old value in memory and try the copy again next time.
                        // Invalid (text that is no value, V17): the store has "something", so the old value is not copied over it.
                        if (read == ReadResult.Unavailable) { complete = false; if (hasOld) b.Property.SetValue(_page, oldValue); }
                        continue;
                    }
                    if (!Equals(current, b.Default)) { b.Property.SetValue(_page, current); continue; }
                    if (!hasOld) continue;
                    b.Property.SetValue(_page, oldValue);
                    Write(b, oldValue);
                }
                catch (Exception ex) { complete = false; SqlToolsLog.Warn("Setting " + b.Id + " was skipped: " + ex.Message); }
            }
            Commit();
            return complete;
        }

        /// <summary>
        /// Copies values of an older Visual Studio's options page (registry values of one hive) into the settings store and the options
        /// object. Only values that differ from the default are imported; they overwrite what is set now. Returns how many options
        /// changed. Call on the UI thread.
        /// </summary>
        public int Import(IReadOnlyDictionary<string, object> raw)
        {
            int changed = 0;
            try
            {
                var old = LegacyOptions.Importable(_bindings.Select(b => b.Option), raw);
                foreach (var b in _bindings)
                {
                    if (!old.TryGetValue(b.Property.Name, out object value) || Equals(value, b.Property.GetValue(_page))) continue;
                    b.Property.SetValue(_page, value);
                    Write(b, value);
                    changed++;
                }
                Commit();
                if (changed > 0) _page.ApplyChanges();
            }
            catch (Exception ex) { SqlToolsLog.Warn("Importing the settings failed: " + ex.Message); }
            return changed;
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

        private enum ReadResult { Value, Unavailable, Invalid }

        /// <summary>Unavailable: the store cannot be read now. Invalid: it holds text that is not a value of the type (for example "abc" for a number).</summary>
        private ReadResult Read(Binding b, out object value)
        {
            value = null;
            try
            {
                var r = _manager.GetReader().GetValue<string>(b.Id, SettingReadOptions.NoRequirements);
                if (r == null || r.Outcome != SettingRetrievalOutcome.Success || r.Value == null) return ReadResult.Unavailable;
                return UnifiedSettingValues.TryParse(b.Property.PropertyType, r.Value, out value) ? ReadResult.Value : ReadResult.Invalid;
            }
            catch (Exception) { return ReadResult.Unavailable; }
        }

        private bool TryRead(Binding b, out object value) => Read(b, out value) == ReadResult.Value;
    }
}
