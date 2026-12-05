using SqlTools.Options;
using SqlTools.Parsing;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace SqlTools.Schema
{
    internal interface ISchemaListener
    {
        void OnSchemaChanged();
    }

    /// <summary>
    /// Decides where the schema for a document comes from:
    ///   1. the nearest sqltools.schema.json above the document (offline / non-SQL-Server / shared with the team),
    ///   2. otherwise the database in the connection string (plus the "additional databases"), cached on disk so
    ///      suggestions work right after VS starts.
    /// Nothing here ever blocks the UI thread; callers get "no schema yet" until a load finishes.
    /// </summary>
    internal sealed class SqlSchemaService
    {
        public const string SchemaFileName = "sqltools.schema.json";
        public static SqlSchemaService Instance { get; } = new SqlSchemaService();

        private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan FileStatInterval = TimeSpan.FromSeconds(5);

        private readonly object _gate = new object();
        private DbSchema _live;
        private string _liveKey;
        private Task _loading;
        private DateTime _lastFailureUtc = DateTime.MinValue;
        private string _lastError;

        private sealed class FileEntry { public DateTime LastWriteUtc; public DateTime CheckedUtc; public DbSchema Schema; }
        private sealed class DirEntry { public DateTime CheckedUtc; public string File; }
        private readonly ConcurrentDictionary<string, FileEntry> _files = new ConcurrentDictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, DirEntry> _dirs = new ConcurrentDictionary<string, DirEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly List<WeakReference<ISchemaListener>> _listeners = new List<WeakReference<ISchemaListener>>();

        private SqlSchemaService()
        {
            // the db.ini folder is read in the background; when it turns out to hold something new, start over
            ConnectionIniReader.Changed += OnOptionsChanged;
        }

        public string LastError => _lastError;

        public void AddListener(ISchemaListener listener)
        {
            lock (_listeners) _listeners.Add(new WeakReference<ISchemaListener>(listener));
        }

        /// <summary>The schema that applies to a document in the given folder, or null if none is available (yet).</summary>
        public DbSchema GetSchema(string documentDirectory)
        {
            try
            {
                if (!string.IsNullOrEmpty(documentDirectory))
                {
                    string file = FindSchemaFileCached(documentDirectory);
                    if (file != null)
                    {
                        var fromFile = LoadFile(file);
                        if (fromFile != null) return fromFile;
                    }
                }
                return GetLive();
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                return null;
            }
        }

        // ------------------------------------------------------------------------- schema file

        private string FindSchemaFileCached(string directory)
        {
            var now = DateTime.UtcNow;
            if (_dirs.TryGetValue(directory, out var cached) && now - cached.CheckedUtc < TimeSpan.FromSeconds(10))
                return cached.File;

            string found = null;
            for (var dir = new DirectoryInfo(directory); dir != null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, SchemaFileName);
                if (File.Exists(candidate)) { found = candidate; break; }
            }
            _dirs[directory] = new DirEntry { CheckedUtc = now, File = found };
            return found;
        }

        private DbSchema LoadFile(string path)
        {
            var now = DateTime.UtcNow;
            if (_files.TryGetValue(path, out var entry) && now - entry.CheckedUtc < FileStatInterval)
                return entry.Schema;

            DateTime write = File.GetLastWriteTimeUtc(path);
            if (entry != null && entry.LastWriteUtc == write)
            {
                entry.CheckedUtc = now;
                return entry.Schema;
            }

            DbSchema schema = null;
            try { schema = DbSchema.FromJson(File.ReadAllText(path), path); }
            catch (Exception ex) { _lastError = "Could not read " + path + ": " + ex.Message; }

            _files[path] = new FileEntry { LastWriteUtc = write, CheckedUtc = now, Schema = schema };
            if (schema != null) Notify();
            return schema;
        }

        // ------------------------------------------------------------------------- live database

        /// <summary>What to load: the connection string, the extra databases, and a key that changes when either changes.</summary>
        private sealed class Request
        {
            public string[] Connections;
            public string[] ExtraDatabases;
            /// <summary>SHA-256 of the connection strings (they can contain a password) and the extra databases; see <see cref="ConnectionKey"/>.</summary>
            public string Key;
        }

        private static Request CurrentRequest(bool fresh = false)
        {
            var conns = SqlToolsOptions.GetConnectionStrings(fresh);
            if (conns.Length == 0) return null;
            var extra = SqlToolsOptions.GetAdditionalDatabases();
            return new Request
            {
                Connections = conns,
                ExtraDatabases = extra,
                Key = ConnectionKey.Compute(conns, extra)
            };
        }

        private DbSchema GetLive()
        {
            var opts = SqlToolsOptions.Current;
            var request = CurrentRequest();
            if (request == null) return null;

            lock (_gate)
            {
                if (_live != null && _liveKey == request.Key)
                {
                    if (opts.AutoRefreshHours > 0 && DateTime.UtcNow - _live.LoadedUtc > TimeSpan.FromHours(opts.AutoRefreshHours))
                        StartLoadLocked(request, opts.AutoRefreshHours);
                    return _live;
                }
                StartLoadLocked(request, opts.AutoRefreshHours);
                return _live != null && _liveKey == request.Key ? _live : null;
            }
        }

        private void StartLoadLocked(Request request, int refreshHours)
        {
            if (_loading != null && !_loading.IsCompleted) return;
            if (DateTime.UtcNow - _lastFailureUtc < RetryAfterFailure) return;
            _loading = Task.Run(() => LoadInBackgroundAsync(request, refreshHours));
        }

        private async Task LoadInBackgroundAsync(Request request, int refreshHours)
        {
            try
            {
                // A cached copy makes suggestions available immediately, even offline.
                var cached = TryReadCache(request.Key);
                bool fresh = false;
                if (cached != null)
                {
                    SetLive(request.Key, cached);
                    fresh = refreshHours <= 0 || DateTime.UtcNow - cached.LoadedUtc < TimeSpan.FromHours(refreshHours);
                }
                if (fresh) return;

                var schema = await SchemaLoader.LoadManyAsync(request.Connections, request.ExtraDatabases).ConfigureAwait(false);
                SetLive(request.Key, schema);
                TryWriteCache(request.Key, schema);
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                _lastFailureUtc = DateTime.UtcNow;
            }
        }

        /// <summary>Forced re-read for the Tools menu command. Returns a message for the user.</summary>
        public async Task<string> RefreshAsync()
        {
            // reads db.ini from disk: keep that off the UI thread
            var request = await Task.Run(() => CurrentRequest(true)).ConfigureAwait(false);
            if (request == null)
            {
                string iniProblem = ConnectionIniReader.LastError;
                return "No connection string is configured.\n\nSet a connection folder (db.ini) or a connection string under Tools > Options > Sql Tools ++ > Database schema, or put a " +
                       SchemaFileName + " file next to your code." +
                       (iniProblem != null ? "\n\nProblem with db.ini:\n" + iniProblem : "");
            }

            try
            {
                var schema = await Task.Run(() => SchemaLoader.LoadManyAsync(request.Connections, request.ExtraDatabases)).ConfigureAwait(false);
                _lastFailureUtc = DateTime.MinValue;
                _lastError = null;
                SetLive(request.Key, schema);
                TryWriteCache(request.Key, schema);

                string others = schema.Databases.Count == 0 ? "" :
                    "\nOther databases: " + string.Join(", ", schema.Databases.Select(d => d.Database + " (" + d.Tables.Count + " tables/views)")) + ".";
                return "Loaded " + schema.Tables.Count + " tables/views and " + schema.Procedures.Count + " stored procedures." + others +
                       (schema.Notes != null ? "\n\n" + schema.Notes : "") +
                       (ConnectionIniReader.LastError != null ? "\n\nNote, db.ini was not used:\n" + ConnectionIniReader.LastError : "") + "\n\n" +
                       "A copy was saved to:\n" + CachePath(request.Key) + "\n(copy it next to your code as " + SchemaFileName + " to share it).";
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                return "Could not read the schema:\n\n" + ex.Message;
            }
        }

        /// <summary>
        /// Reads the database now, without touching the live schema or the cache (for the schema drift report).
        /// Throws with a readable message when there is no connection or it fails.
        /// </summary>
        public async Task<DbSchema> LoadLiveNowAsync()
        {
            var request = await Task.Run(() => CurrentRequest(true)).ConfigureAwait(false);
            if (request == null)
            {
                string iniProblem = ConnectionIniReader.LastError;
                throw new InvalidOperationException("No connection is configured (db.ini folder or connection string under Tools > Options > Sql Tools ++ > Database schema)." +
                                                    (iniProblem != null ? "\n\nProblem with db.ini:\n" + iniProblem : ""));
            }
            return await Task.Run(() => SchemaLoader.LoadManyAsync(request.Connections, request.ExtraDatabases)).ConfigureAwait(false);
        }

        /// <summary>
        /// The saved copy of the current connection's schema and the one before the last change (null where there is none):
        /// [0] = current cache file, [1] = previous version.
        /// </summary>
        public async Task<string[]> GetCacheFilesAsync()
        {
            var request = await Task.Run(() => CurrentRequest(true)).ConfigureAwait(false);
            if (request == null) return new string[2];
            string current = CachePath(request.Key), previous = PreviousPath(request.Key);
            return new[] { File.Exists(current) ? current : null, File.Exists(previous) ? previous : null };
        }

        /// <summary>The nearest sqltools.schema.json in the folder or above it, or null.</summary>
        public static string FindSchemaFile(string folder)
        {
            try
            {
                int hops = 0;
                for (var dir = string.IsNullOrEmpty(folder) ? null : new DirectoryInfo(folder); dir != null && hops < 12; dir = dir.Parent, hops++)
                {
                    string candidate = Path.Combine(dir.FullName, SchemaFileName);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch (Exception) { }
            return null;
        }

        public void OnOptionsChanged()
        {
            _lastFailureUtc = DateTime.MinValue;
            _dirs.Clear();
            Notify();
        }

        private void SetLive(string key, DbSchema schema)
        {
            lock (_gate)
            {
                _live = schema;
                _liveKey = key;
            }
            Notify();
        }

        // ------------------------------------------------------------------------- disk cache

        private static string CacheDirectory() =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SqlToolsPlusPlus");

        private static string CachePath(string key)
        {
            string name = ConnectionKey.ShortName(key);      // the key is already a hash: no password in memory or in the file name
            return Path.Combine(CacheDirectory(), "schema-" + name + ".json");
        }

        private static string PreviousPath(string key) =>
            Path.Combine(CacheDirectory(), "schema-" + ConnectionKey.ShortName(key) + ".previous.json");

        private static bool _cacheFolderPrepared;

        /// <summary>
        /// The cache lives in %LocalAppData% (never roamed; Windows File History skips AppData). The folder is also marked
        /// "not content indexed" so the search indexer leaves it alone; files created in it inherit that. Windows has no
        /// attribute that tells every backup tool to skip a folder, so this is best effort. Never throws.
        /// </summary>
        private static void PrepareCacheFolder(string dir)
        {
            if (_cacheFolderPrepared) return;
            try
            {
                Directory.CreateDirectory(dir);
                var attributes = File.GetAttributes(dir);
                if ((attributes & FileAttributes.NotContentIndexed) == 0)
                    File.SetAttributes(dir, attributes | FileAttributes.NotContentIndexed);
            }
            catch (Exception) { }
            _cacheFolderPrepared = true;
        }

        private static DbSchema TryReadCache(string key)
        {
            try
            {
                string path = CachePath(key);
                if (!File.Exists(path)) return null;
                var schema = DbSchema.FromJson(AtomicFile.ReadAllText(path), "cache");
                schema.LoadedUtc = File.GetLastWriteTimeUtc(path);
                return schema;
            }
            catch (Exception) { return null; }
        }

        private static void TryWriteCache(string key, DbSchema schema)
        {
            try
            {
                string path = CachePath(key);
                string dir = Path.GetDirectoryName(path);
                PrepareCacheFolder(dir);
                string json = schema.ToJson();

                // keep the version we are about to replace, but only when something changed: that is the baseline of the
                // schema drift report ("what is different since the last time the database changed")
                try
                {
                    if (File.Exists(path))
                    {
                        string old = AtomicFile.ReadAllText(path);
                        if (!string.Equals(old, json, StringComparison.Ordinal))
                            AtomicFile.WriteAllText(PreviousPath(key), old, new UTF8Encoding(false));
                    }
                }
                catch (Exception) { }

                // temp file + replace: a crash or a second VS instance never leaves a half-written cache
                AtomicFile.WriteAllText(path, json, new UTF8Encoding(false));
                AtomicFile.DeleteStaleTemps(dir, TimeSpan.FromDays(1));
            }
            catch (Exception) { /* a cache that can't be written is not worth an error */ }
        }

        // ------------------------------------------------------------------------- notifications

        private void Notify()
        {
            var alive = new List<ISchemaListener>();
            lock (_listeners)
            {
                for (int i = _listeners.Count - 1; i >= 0; i--)
                {
                    if (_listeners[i].TryGetTarget(out var l)) alive.Add(l);
                    else _listeners.RemoveAt(i);
                }
            }
            foreach (var l in alive)
            {
                try { l.OnSchemaChanged(); } catch (Exception) { }
            }
        }
    }
}
