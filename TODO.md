# Sql Tools ++ : TODO

Status legend: `[x]` done, `[~]` done but not yet verified on a Windows machine with Visual Studio, `[ ]` open.
Ids (B1, P2 ...) are stable: refer to them when asking for work, and add new items at the bottom of a section.
When something is finished, change its box and add a line to the "Done" log at the end.

## 0. Verify first (things changed without being able to build the extension)

- [x] **V1** Build `SqlTools.csproj` in Visual Studio 2022/2026 and run `cd tests/SqlTools.Tests && dotnet run` (the new `ConnectionIniTests` are included).
- [x] **V2** db.ini: create a file with **Tools > Create SQL Tools db.ini...** and check that the schema loads (Tools > Refresh SQL Tools schema). Also check an existing file whose password was encrypted by another tool: the reader assumes DPAPI + UTF-8 or UTF-16 text and no extra entropy.
- [x] **V3** Options page: "Connection folder (db.ini)" shows a folder-browse button (the `FolderNameEditor` string-based editor attribute is untested).
- [x] **V4** Changing the folder in the options (or editing db.ini on disk) reloads the schema without restarting VS.
- [x] **V5** (S2) Break a db.ini (empty catalog, plain-text password, wrong folder): a warning appears in Output > "Sql Tools ++" and a note in the status bar, also right after VS starts, and again only when the problem changes. Fix it: "no problems any more" appears.
- [x] **V6** (S3) Tools > "Create SQL Tools db.ini...": the dialog opens, Windows and SQL login both write a file that loads (Tools > Refresh SQL Tools schema), an existing file asks before it is replaced, "Use this folder" fills the option. Check that the file written for a SQL login is read back correctly (DPAPI, UTF-8).
- [~] **V7** (S4) After the first load with the new build the cache file name changes (`schema-<16 hex>.json`); old `schema-*.json` files in `%LocalAppData%\SqlToolsPlusPlus` are orphaned and can be deleted once.

- [~] **V8** (S3/S5/S6, db.ini blob) Create a db.ini with the dialog (machine scope, the default) and check that our internal tooling (`ReadIni` + `DecryptPassword`, `DataProtectionScope.LocalMachine`) reads it and connects; also that the schema loads here. Repeat with the "Only my Windows account" box ticked: it loads here, but the internal tool is expected to fail on it.
- [~] **V9** (S6) After a schema load, `%LocalAppData%\SqlToolsPlusPlus` has `schema-<16 hex>.json`, no `~*.tmp` files, and the folder shows "not content indexed" (folder properties > Advanced). Two VS instances refreshing at the same time must not corrupt the file.

- [~] **V10** (F1) Open the ERP solution: Ctrl+. on a table name and on a column inside a SQL string offers "Find SQL usages of ..."; **Tools > Find SQL usages...** with `Users.Email` style input works. Output > "Sql Tools ++" lists `file(line,col): text` lines and double-click opens the right place. Time the first search on the real solution (index of all `.cs` files) and a second one (should only re-read changed files). Check a few `?` lines are really ambiguous.
- [~] **V11** (F2) **Tools > Compare SQL schema...**: dialog opens, radio groups are independent, Browse works. Compare the schema file next to the code (or the cached "previous" version, which exists after the database changed once and was refreshed) with the live database. Check the breaking list against a column you know was dropped/renamed and that its strings are listed.

## 1. Connection and security

- [x] **S1** Connection from a folder: `db.ini` (+ `db.<name>.ini` for extra databases), DPAPI-encrypted password, plain text rejected, read in the background (never blocks the UI thread).
- [x] **S2** Show db.ini problems somewhere visible (status bar / output pane), not only in the "Refresh schema" message. Today a bad db.ini silently falls back to the old connection-string option.
- [x] **S3** Optional: a "Create db.ini" command inside VS (so colleagues do not need PowerShell).
- [x] **S4** Do not keep the plain password in the schema-service cache key (`Request.Key` contains the connection strings; hash it).
- [x] **S5** Docs for colleagues: read-only login with VIEW DEFINITION instead of `sa`.
- [~] **S6** Write the schema cache file atomically (temp file + replace) and consider excluding it from backups.

## 2. Bugs and correctness (from the code review)

- [ ] **B1** Synonyms (`sys.synonyms`), table-valued functions and scalar functions are not in the schema, so queries on synonyms get "Unknown table or view". Load them (resolve a synonym to its target's columns) or add an ignore list.
- [ ] **B2** A login without VIEW DEFINITION loads an incomplete schema without any hint. Warn in the load message when counts look too low.
- [ ] **B3** `DbSchema.BuildIndex` publishes a half-filled dictionary (race with `EnsureIndex`). Build into locals, assign at the end.
- [ ] **B4** `SqlToolsOptions.GetDetection/GetCompletion/GetHoleChecks/GetDatabaseAliases` write the cached object and its version as two statics. Store both in one immutable object.
- [ ] **B5** `SqlToolsOptions.Attach` should call `SqlSchemaService.Instance.OnOptionsChanged()` so squiggles appear right after VS starts, without needing an edit.
- [ ] **B6** `SqlDiagnosticsTagger.StructuralChars` lacks `\n`, `\r`, `'` that `SqlClassifier` has; stale squiggles after some edits.
- [ ] **B7** `ResultClassIndex` keys classes by simple name (same name in two namespaces is merged) and only sees public properties.
- [ ] **B8** `SqlToolsPackage.OnRefreshSchema` is fire-and-forget without try/catch (`FileAndForget`).
- [ ] **B9** Lexer: a `--` comment ends at an interpolation hole (rest of the comment is lexed as SQL); `$action` lexes as operator + word.
- [ ] **B10** `SqlSyntaxChecker` always uses `TSql160Parser`; make the SQL Server version a setting.
- [ ] **B11** Manifest version 3.1.5 vs `AssemblyInfo` 3.1.0.0; verify the `MPF.16.0 [16.0,17.0)` dependency for a VS 2022+/2026 target.
- [ ] **B12** `SqlCompletionSourceProvider.cache` is a plain `Dictionary` (not thread-safe).
- [ ] **B13** Delete dead code: `NaturalTextTaggers/` and `ClassExtensions/MiscExtensions.cs` (nothing consumes `NaturalTextTag`).
- [ ] **B14** No logging: 36 `catch (Exception)` blocks swallow everything and `SqlSchemaService.LastError` is never shown. Add an output pane / ActivityLog.

## 3. Performance

- [ ] **P1** `ResultClassIndex.FindRoot` enumerates the file system (up to 10 folders) on every lookup. Cache per directory.
- [ ] **P2** `ResultClassIndex.Refresh` calls `File.GetLastWriteTimeUtc` per class on every lookup. Throttle (like `SqlSchemaService.FileStatInterval`).
- [ ] **P3** `ResultClassIndex` rescans the whole tree every 30 s when a type is not found (generic `T`, classes from other repos). Add a negative cache.
- [ ] **P4** `SqlDiagnosticsTagger.GetTags` runs model build + checks synchronously; the quick-fix source recomputes on every caret move. Cache results per (snapshot version, region) and share them; debounce typing.
- [ ] **P5** `SqlDocumentModel.Parse` copies the whole file 3 times per keystroke (`GetText`, `ToString`, compare); big files hit the large object heap. Verify incrementally less often, or use a snapshot-backed `SourceText`. Also parses inside a lock.
- [ ] **P6** `SqlRegion.Memo` (20,000 entries) and `SqlSyntaxChecker.Cache` (2,000) are bounded by count, keyed by full text. Use a character budget + LRU, or hash keys.
- [ ] **P7** `DbTable.FindColumn` is a linear scan, used per token in `CheckUnqualified`. Add a dictionary per table. Hoist `ToLowerInvariant` out of the `Fuzzy.Closest` loop.
- [ ] **P8** Completion rebuilds every table item per keystroke; cache the item list per schema/context.
- [ ] **P9** `SqlRegionFinder.ResultTypeOfVariable` walks the whole class for field strings (`const string Sql = "..."`).
- [ ] **P10** Load extra databases in parallel in `SchemaLoader`.

## 4. Features (ordered by expected value)

- [~] **F1** "Where is this column used?": index all SQL strings in the solution, find usages of a table/column. (done, see V10)
- [~] **F2** Schema drift report: diff cached vs live schema (or two schema.json) and list affected strings (needs F1). (done, see V11)
- [ ] **F3** "Validate against server": `sp_describe_first_result_set` + `SET PARSEONLY` on the string under the caret; exact result columns/types for the result-class check and "Copy C# class".
- [ ] **F4** Safety lints: UPDATE/DELETE without WHERE, `SELECT *`, function on a column in WHERE, varchar column vs N'' literal.
- [ ] **F5** Per-repo config file (`sqltools.config.json`) for wrappers, safe expressions, database constants, attribute names, instead of per-user options.
- [ ] **F6** Synonym / function / procedure-parameter support in completion and hover (`EXEC proc` parameters). Related to B1.
- [ ] **F7** Quick fixes: expand `SELECT *`, generate INSERT/UPDATE for a table, rename alias in the string.
- [ ] **F8** Optional "convert to parameters" quick fix (configurable templates, because the wrappers are non-standard).
- [ ] **F9** Formatter that keeps comments (today it refuses when there are comments).
- [ ] **F10** Status-bar indicator: schema loaded / age / last error.

## 5. Settings page and UI

- [ ] **U1** Move the options to the Visual Studio 2026 settings experience. Today `SqlToolsOptionPageGrid` is a `DialogPage`, which VS 2026 shows with the banner "These settings haven't been migrated yet" and opens in the legacy Options dialog. Notes from a first look (verify against current docs before starting):
  - VisualStudio.Extensibility has a settings API (`SettingCategory`, `Setting.*`, `SettingsDefinition`/`SettingsPage` in the out-of-process model); VS 2026 18.12 SDK mentions support for the "unified settings experience".
  - Unknown yet: whether an in-process VSSDK package (as this extension is) can contribute to it directly or needs a hybrid (in-process package + VisualStudio.Extensibility part). Needs a spike.
  - Keep all option reads behind `SqlToolsOptions` so the storage can change without touching the rest of the code.
  - Keep the old `DialogPage` working until the new page is verified (settings migration, keep property names).
- [ ] **U2** Group the options (Detection, IntelliSense, Database schema, Syntax, Interpolated values) the same way in the new page.

## 6. Housekeeping

- [ ] **H1** CI pipeline: build the vsix and run `dotnet run` in `tests/SqlTools.Tests`.
- [ ] **H2** Bump the manifest version on every release (VS only updates an installed extension when the version is higher).
- [ ] **H3** Keep `PROJECT_MAP.md` up to date when files are added, moved or removed.

## Done log

| Date | Item | Notes |
|------|------|-------|
| 2026-12-04 | S1 | db.ini reader, `ConnectionIniParser` + tests, `tools/New-DbIni.ps1`, option "Connection folder (db.ini)", README section. Parser tests and reader logic were run outside VS (see V1 to V4 for what still needs checking). |
| 2026-12-04 | S2 | `ConnectionIniReader.ProblemChanged` event (fires when the problem text changes), `Logging/SqlToolsLog` (Output pane "Sql Tools ++" + status bar, queued to the UI thread), `Logging/ConnectionProblemReporter` (says what is used instead: other files, the connection string option, or nothing). db.ini is also read at package start so a problem shows up before the first edit. The Refresh command now logs its result too. See V5. |
| 2026-12-04 | S3 | Command "Create SQL Tools db.ini..." (Tools menu, id 0x0101): `Dialogs/CreateDbIniDialog`, text/validation in `Parsing/ConnectionIniWriter` (tested), DPAPI + atomic write in `Schema/ConnectionIniFile`. Offers to set the folder option and to load the schema. Writes exactly the four positional lines, no comments, so other tools reading the file still work. Tests: writer round-trips through `ConnectionIniParser`. See V6. |
| 2026-12-04 | S4 | `Parsing/ConnectionKey`: the schema key is the SHA-256 of the connection strings + extra databases; the cache file name uses its first 16 hex characters. Tests added. The connection strings themselves are still needed in memory to connect (`Request.Connections`). See V7. |
| 2026-12-04 | S5 | `docs/read-only-login.md`: which catalog views are read, T-SQL to create a login with only `VIEW DEFINITION` (SQL and Windows), how to check it, what it does not hide (module text). README links to it; the create dialog text mentions it. |
| 2026-12-04 | S6 | `Parsing/AtomicFile` (flushed temp file `~name.<guid>.tmp` + `File.Replace`/`Move`, retries, tolerant reader, stale temp cleanup, tests). Used for the schema cache in `SqlSchemaService` and for db.ini in `ConnectionIniFile`. The cache folder gets `NotContentIndexed`. Backups: Windows has no attribute that every backup tool honours; the cache is in LocalAppData (not roamed, skipped by File History), so nothing more is done. See V9. |
| 2026-12-04 | db.ini blob | The dialog wrote DPAPI **current-user** blobs, but the internal tool decrypts with `LocalMachine` only. The writer now uses the machine scope by default (`NewIniConnection.CurrentUserOnly`, checkbox in the dialog for the old behaviour); the reader tries machine scope first, then current user. Encoding is unchanged (UTF-8, no entropy, `DPAPI:` + base64), so only the scope flag differed; DPAPI blobs are never byte-identical anyway (random salt). `tools/New-DbIni.ps1` was not in the repository; references to it were replaced by the dialog. See V8. |
| 2026-12-05 | F1 | `Parsing/SqlUsage.cs` (`SqlUsageExtractor`: real tables and columns of a string, aliases resolved, bare columns attached to candidate tables, no schema needed; `SqlUsageQuery`: schema-aware matching with certain / possible hits; `UsageTarget` input parser; `UsageReport`), `Detection/SqlUsageIndex.cs` (parallel scan of the solution's .cs files, per-file time stamp reuse, in memory), `Commands/SqlUsageCommands.cs`, quick fix `FindUsagesAction`, command "Find SQL usages..." (0x0102), `SqlToolsLog.Raw` (clickable Output lines), `Dialogs/PromptDialog`. `ResultClassIndex.EnumerateSources`/`MaxFiles` made internal and shared. Tests: `UsageTests`. |
| 2026-12-05 | F2 | `Parsing/SchemaDiff.cs` (`SchemaDiff`: tables, columns, types, nullability, PK, procedures, other databases, rename hints; `DriftReport`), command "Compare SQL schema..." (0x0103) with `Dialogs/SchemaCompareDialog`, `SqlSchemaService.LoadLiveNowAsync` (read-only), `GetCacheFilesAsync`, `FindSchemaFile`, and a "previous version" copy of the cache (`schema-<key>.previous.json`, written only when the schema changed) used as baseline. Not done: procedure call search (would need an EXEC index), views affected by a changed column. |
