# Sql Tools ++ : project map

A short guide to the code so a contributor (or an assistant in a new session) does not have to read all ~9,000 lines first.
Keep it current (see TODO H3). Line counts are approximate.

## What it is
A Visual Studio extension (net48, Visual Studio 2026 18.12+ only, SDK 18.12) that understands SQL inside C# strings: colouring, schema-aware completion,
squiggles for unknown tables/columns, T-SQL syntax errors, checks on interpolated `{values}`, hover info, quick fixes
(rename, wrap, "Copy C# class", Format SQL), "Find SQL usages" across the solution and a schema drift report. Origin: a fork of an older SqlTools extension, rewritten (see LICENSE.md).
The target code base is an ERP with verbatim C# SQL strings and its own value wrappers (`mn.sql_str`, `mn.sql_num` ...).

## Data flow (one keystroke)
```
ITextSnapshot
  -> Detection/SqlDocumentModel      Roslyn syntax tree per buffer, updated incrementally; caches regions per snapshot
  -> Detection/SqlRegionFinder       string literal / interpolated string / "a"+b+"c" -> SqlRegion, with a detection tier
       Parsing/VirtualSqlText        C# literal text rewritten to SQL text of the SAME LENGTH (offsets map 1:1 to the buffer);
                                     {holes} become the char \u0001; segments map virtual offsets back to buffer positions
  -> Parsing/SqlLexer                tokens (never throws, never loops forever)
  -> Parsing/SqlModel (Builder)      scopes, table sources, aliases, CTEs, derived tables, column references
  -> engines (all pure, no VS types):
       SqlHighlighter (colours)  SqlCompletionEngine (suggestions)  SqlDiagnosticsEngine (unknown table/column, ambiguity)
       SqlHoleChecks (interpolated values)  SqlSyntaxChecker (ScriptDom)  SqlResultMapping (+ ResultClassIndex)  SqlFormatter
  -> VS layer turns results into classification spans / error tags / completion items / quick fixes
```

## Folders and files
| Path | Role |
|---|---|
| `SqlToolsPackage.cs`, `.vsct` | AsyncPackage: hosts the options (settings manifest) and the Tools-menu commands (Refresh schema, Create db.ini, Find SQL usages, Compare SQL schema, Import settings of an older Visual Studio). Editor features are MEF parts and do not need it. |
| `Options/SqlToolsOptionPageGrid.cs` | The options: one property per option, with `[Category]` (= group of the page), `[DisplayName]`, `[Description]`, default and, where the code ignores an option, `[UnifiedSetting(EnabledWhen=..., SubGroup=...)]`. **This class is the single source** of the Visual Studio 2026 page: the registration file is generated from it. A plain class (the old `DialogPage` is gone, TODO U3); keep its name and namespace, they are the registry key of the old values. |
| `UnifiedSettings/sqlToolsPlusPlus.registration.json` | The settings page of Visual Studio 2026 (Unified Settings): **generated, do not edit**. Regenerate: `cd tests/SqlTools.Tests && dotnet run -- --write-manifest`. Registered with `[ProvideSettingsManifest]` on the package and shipped via `IncludeInVSIX` in the csproj. Setting ids are in the roaming profile: never rename. |
| `Options/UnifiedSettingsBridge.cs` | Settings store (master) -> the options object: reads values, listens for changes, `Push` (a command changed an option), one-time copy of the old page's values, `Import`. Only string values are used (like Roslyn's persister). |
| `Options/LegacyOptions.cs`, `Options/LegacyOptionsRegistry.cs` | The values the old options page left in the registry: which of them to import (tested, VS-free) and the registry reader (this instance for the one-time migration, older Visual Studio hives for the import command). |
| `Options/UnifiedSettingIds.cs`, `Options/UnifiedSettingValues.cs`, `Options/UnifiedSettingAttribute.cs` | VS-free rules: setting ids, groups, sub-groups, category order, buttons and the old page id; value <-> text conversion; `enableWhen`/`SubGroup` marker. Tested. |
| `Parsing/ConnectionList.cs` | Splits "Additional connection strings" (line breaks or `\|\|`; the page has a single-line box). |
| `Options/SqlToolsOptions.cs` | Thread-safe typed access to the settings with version-based caches (`GetDetection`, `GetCompletion`, `GetConnectionStrings` ...). Returns defaults until the package has loaded. |
| `Schema/DbSchema.cs` | Schema model (tables, columns, FKs, procedures, other databases), JSON in/out, `FindTable`, `Fuzzy` ("did you mean"). |
| `Schema/SqlSchemaService.cs` | Which schema applies: nearest `sqltools.schema.json`, else live DB (disk cache in `%LocalAppData%\SqlToolsPlusPlus`, written atomically). Background loads, listeners for changes. |
| `Schema/SchemaLoader.cs` | Reads catalog views from SQL Server (tables/views, columns, FKs, procedures, extra databases). |
| `Schema/ConnectionIniReader.cs` | db.ini folder: DPAPI password, background refresh, `Changed` and `ProblemChanged` events. Parsing is in `Parsing/ConnectionIniParser.cs`. |
| `Schema/ConnectionIniFile.cs` | Writes a db.ini (DPAPI password, machine scope by default = same as the internal tooling; atomic write). Text and validation are in `Parsing/ConnectionIniWriter.cs`. |
| `Parsing/AtomicFile.cs` | Atomic file write (temp + replace), tolerant read, stale temp cleanup. Used by the schema cache and db.ini. |
| `Parsing/ConnectionKey.cs` | SHA-256 key for "which connections did this schema come from" (no password in the key or the cache file name). |
| `Logging/` | `SqlToolsLog` (Output pane "Sql Tools ++" + status bar, any thread, never throws, never log passwords), `ConnectionProblemReporter` (db.ini problems). |
| `Parsing/SqlUsage.cs` | F1 core: `SqlUsageExtractor` (tables/columns a string uses, no schema needed), `SqlStringEntry`, `SqlUsageQuery` (certain vs possible matches), `UsageTarget` (parses "dbo.Users.Email"), `UsageReport` (Output lines `file(line,col): text`). |
| `Parsing/SchemaDiff.cs` | F2 core: `SchemaDiff.Compute(baseline, current)`, `DriftReport.Format` (breaking changes with the strings that use them). |
| `Detection/SqlUsageIndex.cs` | Scans the solution's .cs files with the editor's detection, builds `SqlStringEntry` lists, reuses files whose time stamp and size did not change. In memory only. |
| `Commands/SqlUsageCommands.cs` | Background orchestration of "Find SQL usages" and "Compare SQL schema"; output goes to the Output pane via `SqlToolsLog.Raw`. |
| `Dialogs/PromptDialog.cs`, `Dialogs/SchemaCompareDialog.cs` | Input box for the usage search; baseline/compare-with chooser for the drift report. |
| `Dialogs/CreateDbIniDialog.cs` | WinForms dialog of the "Create SQL Tools db.ini..." command (handler in `SqlToolsPackage`). |
| `Detection/` | Finds SQL in C#: `SqlDocumentModel`, `SqlRegionFinder` (name/API/comment/attribute hints, result type of `GetRecordAsync<Foo>`), `SqlRegion`, `ResultClassIndex` (properties of result classes scanned from the .cs files of the solution folder), `ClassEditor` (adds a property to a class), `FormatTarget`. |
| `Parsing/` | The language engines listed above plus `SqlVocabulary` (keywords, functions, types), `SqlHeuristics` (name and content heuristics), `SqlSelectList` (columns a SELECT produces; derived tables/CTEs). **VS-independent: keep it that way.** |
| `Classifiers/` | `SqlClassifier` (colours), classification type/format definitions. |
| `Completions/` | `SqlCompletionSource` (async completion). |
| `Diagnostics/` | `SqlDiagnosticsService` (runs all checks, maps to buffer positions), `SqlDiagnosticsTagger` (squiggles), `SqlQuickFixes` (Ctrl+. actions). |
| `QuickInfo/` | Hover info for tables/columns (`SqlQuickInfoSource`). |
| `NaturalTextTaggers/`, `ClassExtensions/` | Leftovers of the original extension; nothing uses them (TODO B13). |
| `tests/SqlTools.Tests/` | Console test runner (`dotnet run`, net8.0), no VS needed. |
| `docs/read-only-login.md` | How to create the read-only SQL login (VIEW DEFINITION) the extension should use. |
| `TODO.md` | Work list with stable ids and a done log. |

## Conventions and rules that matter
- **Offsets**: anything in `Parsing/` works on virtual text offsets. Only `VirtualSqlText` / `SqlRegion` convert to buffer positions. Never assume virtual offset == buffer offset.
- **Threading**: classifier, tagger and completion are called from several threads. Never block on I/O or the network in them: schema, class index and db.ini all load in the background and notify listeners (`ISchemaListener`, `IClassIndexListener`, `ConnectionIniReader.Changed`) when ready. Until then lookups return null ("unknown"), and checks must stay quiet when something is unknown.
- **Never throw into the editor**: editor entry points wrap everything in try/catch and fail soft (no colour, no squiggle). `SqlToolsLog` exists (Output pane); most catch blocks do not use it yet (TODO B14).
- **Adding an option**: property in `SqlToolsOptionPageGrid` with `[Category]` (one of the five groups), `[DisplayName]`, `[Description]` and an initialiser -> typed getter or cache in `SqlToolsOptions` (bump/consume `Version`) -> use it -> run `dotnet run -- --write-manifest` in `tests/SqlTools.Tests` to regenerate the settings page file (the tests fail until you do). In "Database schema" also give `[UnifiedSetting(SubGroup = "Connection" | "Checks and hover info" | "Result classes")]`. Keep the property names stable (saved settings, and the setting id comes from the name).
- **Caches**: regions are cached per snapshot in `SqlDocumentModel`; tokenising is memoised by text in `SqlRegion.Memo`; ScriptDom results by text in `SqlSyntaxChecker`.
- **Tests**: `tests/SqlTools.Tests.csproj` compiles `SqlTools/Parsing/*.cs` and a fixed list of Detection/Schema files (no Visual Studio assemblies). New logic that can be tested without VS belongs in `Parsing/` (picked up automatically) or must be added to that list. Helpers: `T.Check`, `T.Eq`, `T.Schema()` (sample schema). Register a new test class in `Program.cs`.
- **Files**: LF line endings, UTF-8. Patches are plain unified diffs (`git apply`), no author or commit metadata.

## Where to look for common requests
| Request | Start here |
|---|---|
| A string is (not) detected as SQL | `Detection/SqlRegionFinder.cs` (`DetectHint`), `Parsing/SqlHeuristics.cs`, option "Detection sensitivity" |
| Wrong colour | `Parsing/SqlHighlighter.cs`, `Parsing/SqlVocabulary.cs` |
| Completion item missing/wrong | `Parsing/SqlCompletionEngine.cs` (`Analyze` = what is at the caret, `BuildItems` = what to offer) |
| False or missing "unknown table/column" | `Parsing/SqlDiagnosticsEngine.cs`, `Parsing/SqlModel.cs`, `Parsing/SqlSelectList.cs`, schema content (`Schema/`) |
| Warnings about `{values}` | `Parsing/SqlHoleChecks.cs` (wrappers/safe expressions are options) |
| Result class warnings, "Copy C# class" | `Parsing/SqlResultMapping.cs`, `Detection/ResultClassIndex.cs`, `Diagnostics/SqlQuickFixes.cs` |
| Syntax errors | `Parsing/SqlSyntaxChecker.cs` (Microsoft ScriptDom) |
| Slow typing | `Diagnostics/SqlDiagnosticsTagger.cs`, `Detection/SqlDocumentModel.cs`, TODO section 3 |
| Find usages / schema drift | `Parsing/SqlUsage.cs`, `Parsing/SchemaDiff.cs`, `Detection/SqlUsageIndex.cs`, `Commands/SqlUsageCommands.cs`, `docs` section in README |
| Connection / schema loading | `Schema/SqlSchemaService.cs`, `Schema/ConnectionIniReader.cs`, `Schema/SchemaLoader.cs` |
| Read-only login for the schema | `docs/read-only-login.md` |
| Options page: groups, buttons, import of old settings | `Options/UnifiedSettingIds.cs` (groups, sub-groups, buttons), `tests/SqlTools.Tests/ManifestGenerator.cs`, `Options/UnifiedSettingsBridge.cs`, `Options/LegacyOptions*.cs`, `SqlToolsPackage.cs` (`OnImportOldSettings`) |
| db.ini problems not visible / creating a db.ini | `Logging/ConnectionProblemReporter.cs`, `Schema/ConnectionIniFile.cs`, `Dialogs/CreateDbIniDialog.cs`, `SqlToolsPackage.cs` |

## Working with an assistant: what to upload to save effort
- Always: `PROJECT_MAP.md` and `TODO.md`, and say which TODO ids to work on.
- Then only the folders that the id touches (the table above says which). For "review everything" requests upload the whole source.
- Leave out: `bin/`, `obj/`, `.vs/`, `.git/`, `packages/`, `*.png` (Resources), `.vsix` files.
- If you changed files after the last patch, mention it or upload those files again; a patch is made against the zip you upload.
- Say whether you built and ran the tests since the last patch (TODO "Verify first" items).
