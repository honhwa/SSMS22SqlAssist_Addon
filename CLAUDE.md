# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## ภาษา / Language

- ตอบกลับผู้ใช้เป็น **ภาษาไทย** เสมอ (Always respond in Thai).
- คำศัพท์ทางเทคนิค (เช่น completion source, commit manager, MEF, VSIX, reflection, schema cache, tool window)
  ให้คงคำภาษาอังกฤษไว้ได้ ไม่ต้องแปล
- ใน repo นี้คอมเมนต์ในโค้ดเป็น **ภาษาอังกฤษ** — เขียนเพิ่มเป็นภาษาอังกฤษให้กลมกลืนกับของเดิม
  ส่วนข้อความที่ผู้ใช้เห็น (README, ข้อความในตัวติดตั้ง `SqlAssist.Setup`) เป็นภาษาไทย

## What this is

SqlAssist: an SSMS 22 extension (VSIX) that replaces the parts of dbForge SQL Complete / dbForge Search the user
actually uses — `*` expansion on Tab, auto table aliases, FK-based JOIN suggestions, fuzzy completion, snippets, and
a dockable object-search tool window. `README.md` (Thai) is the user manual; `CONTEXT.md` is the domain glossary
(Active Connection, Schema, Search Index, Search Item, Definition, Table Script, Match…) — use those terms.

## Commands

```powershell
dotnet test tests\SqlAssist.Core.Tests                                   # all tests (xUnit, Core only)
dotnet test tests\SqlAssist.Core.Tests --filter "FullyQualifiedName~SearchMatcherTests"   # one class
dotnet test tests\SqlAssist.Core.Tests --filter "FullyQualifiedName~CompletionTests.<Method>"  # one test
dotnet build src\SqlAssist.Vsix -c Release      # -> src\SqlAssist.Vsix\bin\Release\net48\SqlAssist.vsix
.\build-setup.ps1                               # icons -> tests -> Setup exe -> dist\SqlAssistSetup-<version>.exe
.\install.ps1 / .\uninstall.ps1                 # install the built .vsix into SSMS 22 via SSMS's VSIXInstaller
.\clear-ssms-cache.ps1                          # when SqlAssist menus don't appear after install
```

- **Version lives only in `Directory.Build.props`.** It flows to assemblies, the .vsix manifest (the
  `StampVsixVersion` target in `SqlAssist.Vsix.csproj` overwrites the placeholder in the merged manifest and fails
  the build on mismatch) and the setup exe name. Bump it for every release.
- **Every change gets a `CHANGELOG.md` entry** (Thai, user-facing: เพิ่ม / เปลี่ยน / แก้ไข) under `## [Unreleased]`;
  when bumping the version, rename that heading to `## [x.y.z] - YYYY-MM-DD` and open a new `[Unreleased]`.
  `publish-release.ps1` refuses to publish without the version's section and uses it (plus any unreleased versions
  since the previous release) as the text on the GitHub Releases page; `-UpdateNotes [-ForVersion x.y.z]` rewrites
  an existing release's text.
- **Every release also gets an entry in `REVISION_HISTORY.md`** (Thai, a short per-version summary of the CHANGELOG
  section): a row at the top of the table plus a `## x.y.z - YYYY-MM-DD` section above the previous one.
  `publish-release.ps1` refuses to publish a version that has no `## x.y.z - ` heading there.
- Building needs no SSMS installed. Debugging: SSMS 22 has no experimental instance — install the extension first,
  then F5 (start program is `Ssms.exe /log`) or attach.
- Runtime log: `%LOCALAPPDATA%\SqlAssist\SqlAssist.log` (Tools › SqlAssist › Options… › the Open Log button, which opens it in the default `.log` editor). User files:
  `%APPDATA%\SqlAssist\snippets.xml`.

## Architecture

Three projects (`SqlAssist.sln`) plus tests:

- **`src/SqlAssist.Core`** (netstandard2.0) — pure logic, no VS/SSMS references: `Sql/` (tokenizer, context
  analyzer that figures out which tables/aliases are in scope and what kind of completion the caret wants),
  `Completion/` (fuzzy matcher, alias generator, JOIN suggester, star expander, `CrudScriptBuilder` for the Search window's CRUD procedures), `Snippets/`, `Results/` (scripts from result-grid cells,
  the UPDATE script builder, a cell cache), `Schema/` (schema model,
  SQL type formatting), `Search/` (search matcher with match-case/whole-word/wildcards, `CREATE TABLE` preview
  builder, `UsageFinder`/`UsageTarget`: merges the rows the database says refer to an object with the Search Index, and finds a column's usages by text), `Formatting/` (the SQL formatter), `Hints/` (function parameter hints: `FunctionCallFinder` finds the innermost call and argument index from the tokens before the caret,
  `BuiltInSignatures` is the table of known built-in syntaxes, `ParameterHints` resolves a call to a signature — built-in, or a user function from
  `SchemaModel` — and builds the line with the active parameter), `Environments/` (`EnvironmentResolver`: the one place that turns server + database into
  an environment, used by the indicator and by history; `EnvironmentJson` import/export), `History/` (query history: `QueryHistoryStore` over `SqliteConnection`,
  a P/Invoke wrapper of Windows' own `winsqlite3.dll` so nothing native ships; `QueryHistoryRecorder` writes on a background queue; `SensitiveDataRedactor`
  replaces secrets or refuses the script; `ExecutionOutcome` never turns an unconfirmed result into Success), `Risk/` (UPDATE/DELETE without WHERE, TRUNCATE, DROP TABLE analyzer) and `Settings/`
  (`settings.xml`). `Sql/SqlStatementScanner` splits text into GO batches and statements (no grammar: a statement starts at a
  statement keyword unless the word before it continues the current one); the formatter and the risk check both build on it.
  All unit tests target this layer; put testable logic here, not in the Vsix project.
- **`src/SqlAssist.Vsix`** (net48, WPF) — SSMS glue. It does **not** reference the Core assembly: Core's `.cs`
  files are compiled in via a linked `<Compile Include="..\SqlAssist.Core\**\*.cs">`, so the extension ships as one
  DLL. Pieces:
  - `Editor/` — MEF exports for the async-completion API (`SqlCompletionSource`, `SqlItemManager`,
    `SqlCommitManager`, `SqlCompletionPresenter`) bound to the SQL content type, plus `TabCommandFilter`, which owns
    the Tab key order: snippet → commit open completion → expand `*` → plain Tab.
    Also here: `ParameterHintTip` (function parameter hints, an `IToolTipPresenter` like `ExpansionTip`; reads only the text before the caret,
    never queries the database — a user function needs an already loaded schema; Esc closes it without being marked handled; yields to completion,
    quick info and the expansion tip, which flags itself in `view.Properties[ParameterHintTip.ExpansionTipKey]`).
  - `Connection/ActiveConnection.cs` — reads the active query window's server/database/login from SSMS's
    `SQLEditors` assembly **by reflection** (no public API; no SSMS DLL referenced at build). Every step must
    tolerate members disappearing in later SSMS builds. Falls back to the last known connection. Windows/SQL auth
    only so far (Entra ID is planned in `docs/superpowers/plans/2026-11-14-entra-id-auth.md`; `EntraProbe` is that plan's
    temporary Task 0 diagnostic). DB access uses the in-box `System.Data.SqlClient`, and every loader opens its connection
    through `ConnectionTarget.OpenAsync` (the one place that will add an Entra access token); cache keys come from Core
    `Schema/ConnectionKey`.
  - `Schema/` — `SchemaLoader` queries catalog views; `SchemaCache` keys by server+login+database, 10-minute TTL,
    and reloads (≥30s apart) when a query names a table the cache doesn't know.
  - `Search/` — the Search tool window (`SearchToolWindow`/`SearchControl`), `SearchIndexLoader`/`SearchIndexCache`
    (per-database in-memory index, 10-minute stale-while-revalidate, loads databases one by one and streams results),
    `SearchSettings` (object-type/match options, in memory only: every SSMS session starts from the defaults).
    The result row's context menu adds two things: **Find Usages** (`UsageLoader` runs read-only catalog queries with the names as parameters for the
    target's own database only; `SearchControl` swaps the grid into a Usages view, keeping the search results aside for Back / Esc, and a new search
    or an in-flight one drops/stops it) and **Generate CRUD procedures** (`CrudWindow`; the script goes through `ScriptDelivery` with a `USE [db]`
    in front, never executed; the name pattern and `CREATE OR ALTER` are remembered in `settings.xml` `<Crud>`). The Usages SQL and the Shift+F12 key
    in the grid have not been confirmed against every SSMS build; the shell may take Shift+F12 before the grid sees it.
  - `Results/` — results grid › Generate Script As (INSERT / INSERT #tmpTable / WHERE IN() / WHERE AND OR / UPDATE
    to new window, clipboard or file). `ResultsGridReader` reads the focused grid by reflection
    (`Microsoft.SqlServer.GridControl`'s GridControl: `SelectedCells`, `GridStorage` = SQLEditors' `QEResultSet`, whose
    storage column 0 is the row-number column). The submenu hangs off SSMS's grid context menu
    (`{33F13AC3-80BB-4ECB-85BC-225435603A5E}:0x70`). Ctrl+J,<key> is caught in `ComponentDispatcher.ThreadPreprocessMessage`
    only while a grid has focus. Script text comes from Core `Results/ResultScriptBuilder`; UPDATE is the exception: it opens
    `UpdateScriptWindow` (target table and key columns chosen by the user, never guessed) and uses `UpdateScriptBuilder`.
    `ResultColumn.IsIdentity` comes from the grid's schema row (`IsIdentity` / `IsAutoIncrement`; not yet confirmed in real SSMS):
    INSERT wraps a selected IDENTITY column in `SET IDENTITY_INSERT` or leaves it out (`settings.xml` `<Results InsertIdentity>`,
    Options › Results), and the UPDATE window starts such a column as a key instead of SET.
    `ScriptDelivery` sends any generated text to a new query window, the clipboard or a file (never executes it).
  - `Formatting/` — `FormatSqlCommand` (Ctrl+K, Ctrl+Shift+F, the Tools menu, and a second command `cmdFormatSqlContext` on the
    query editor's right-click menu: SSMS's `IDM_SQLWB_SQLSCRIPT_CONTEXT` = 0x50 in the same `{33F13AC3-…}` group as the grid's
    0x70): formats the selection or the document in one edit (one Undo),
    replacing only the differing stretch and mapping the caret with `SqlFormatter.MapOffset`. The formatter only changes
    whitespace, keyword case and the end of a line a list comma sits at, and re-checks that on its own output
    (`SqlFormatter.Compare`: same tokens, comments and GO structure) or leaves the text alone. Only reserved words and
    positionally certain function/type words are re-cased (`KeywordCaser`), because a database may be case-sensitive.
  - `Risk/` — Check SQL Risks (`RiskCheckCommand`, `RiskWindow`: click a row to jump) and the experimental
    `ExecuteGuard`, a priority command target (off unless Options says so; nothing is registered while off) that asks before
    `Query.Execute` runs a script with findings. Which commands count as Execute is looked up by name through DTE and logged;
    it has not been confirmed against every way of executing, so never describe it as a guarantee.
  - `Connection/QueryWindow.cs` + `SsmsMembers.cs` — one watcher per query window (found from the editor's HWND, not from "the active window"): connection and
    execution events of `SqlScriptEditorControl` / `DisplaySQLResultsControl` by reflection, every member optional. `Environments/EnvironmentMargin` (top / bottom /
    left editor margins) and `History/QueryHistoryService` both listen to it; neither polls, opens a connection or runs SQL. History starts at SSMS's own
    `ScriptExecutionStarted`, so what `ExecuteGuard` cancels never gets there. Member names were checked against SQLEditors 22.200; timing is not confirmed in real SSMS.
    Never log SQL text or pass history to the AI Assistant.
  - `History/` — `QueryHistoryToolWindow`/`QueryHistoryControl` (Ctrl+Alt+H; off until the user opts in; data in `%LOCALAPPDATA%\SqlAssist\query-history.db`).
  - `Assistant/` — the AI Assistant chat, currently switched off: `EnableAiAssistant` in `SqlAssist.Vsix.csproj` (defines `AI_ASSISTANT`)
    brings back its menu item, tool window and Options page. `AssistantEditorBridge` and `AssistantUi` are used elsewhere too.
  - `Settings/` — `SettingsProvider` (`%APPDATA%\SqlAssist\settings.xml`, re-read when the file changes) and `OptionsWindow`.
    `DialogHost` shows WPF windows owned by SSMS's main window; the windows are plain `Window`s so they can be rendered
    outside SSMS to check their layout (keep `ThreadHelper.ThrowIfNotOnUIThread` out of their constructors).
  - `Update/` — online update: `UpdateService` reads GitHub's `releases/latest` for `kriangdet-chuaboonjun/SSMS22SqlAssist_Addon`
    (daily on startup via background `ProvideAutoLoad`, or Tools › SqlAssist › Check for Updates), shows
    `UpdateInfoBar`, and on request downloads the release's `SqlAssistSetup-*.exe` (SHA-256 checked against the
    asset's GitHub digest) and starts it — the setup window then waits for SSMS to close. Version/asset parsing and
    the check/skip policy live in Core `Update/`. State: `%LOCALAPPDATA%\SqlAssist\update.txt`.
    Releases are published with `.\publish-release.ps1` (needs `$env:GITHUB_TOKEN`; text from `CHANGELOG.md`).
    "Install when SSMS closes" starts the downloaded setup with `/installonexit`, which waits (windowless) for every SSMS
    to exit, then installs behind a small `InstallOnExitForm` (progress, done / failed) and leaves `update-result.txt` for
    the next start to report. The waiter logs its own steps to `SqlAssist.log` through `SetupLog`.
  - `SqlAssistPackage.cs` + `SqlAssistPackage.vsct` — the AsyncPackage, Tools-menu commands, Ctrl+Shift+R refresh, the
    Ctrl+K, Ctrl+Shift+F key binding (checked against VS's defaults, SSMS 22's own profile — its built-in Format SQL is
    Ctrl+K, Ctrl+Q — and SqlAssist's keys). Bump `ProvideMenuResource` whenever the .vsct changes.
- **`src/SqlAssist.Setup`** (net48 WinForms) — `SqlAssistSetup.exe`. Its build depends on the Vsix project and
  embeds `SqlAssist.vsix` as a resource (`EmbedVsix` target); `SetupEngine` detects SSMS 22, the installed version
  (per-user under `%LOCALAPPDATA%\Microsoft\SSMS\22.0_*\Extensions`), whether SSMS is running, and drives SSMS's own
  `VSIXInstaller.exe` (uninstalls first so same-version reinstall works). CLI: `/install`, `/uninstall`
  (exit codes 0 ok, 1 fail, 2 SSMS running, 3 no SSMS 22). After installing it copies itself to
  `%LOCALAPPDATA%\SqlAssist\SqlAssistSetup.exe` and writes an HKCU `...\Uninstall\SqlAssist` key so it shows in
  Programs and Features; that entry runs the copy with `/remove` (the window, "uninstall" preselected).

Conventions that matter inside SSMS: exceptions must never escape into the editor — catch and write to `Log`
instead. Connection/reflection code runs on the UI thread (`ThreadHelper.ThrowIfNotOnUIThread`).

Completion ranking (`SqlItemManager`, once something is typed): `FuzzyMatcher` score (tiers 100 apart) plus small bonuses carried on
the item — `ItemProps.ScoreBonus` from Core `KeywordPreference` (WHERE after `FROM t alias`, via `CaretContext.IsAfterTableSource`) and,
when Options › Editor › LearnFromUsage is on, `UsageStore.Bonus(ItemProps.UsageKey)` (Core `UsageStats`: frecency, ≤ 8 points, keywords/snippets
global, everything else per server+database; recorded in `SqlCommitManager`, saved to `%LOCALAPPDATA%\SqlAssist\usage.txt`, never logged).
Keep every bonus well under a tier gap so it only reorders equally good matches.

Statement boundaries for completion are `;`, `GO` or a blank line — except a blank line inside parentheses or right
after a CTE (`WITH x AS (...)` ⏎⏎ `SELECT`). CTE and derived-table columns come from the query text
(`DerivedTable`, linked to `TableRef.Derived`; `SchemaModel.Find(TableRef)` resolves them, borrowing types and
MS_Description from the columns they pass through). TVF columns are loaded with the schema and hang off `DbRoutine.Columns`
(`SchemaModel.FindFunctionTable`); built-in TVFs (STRING_SPLIT, OPENJSON) are unknown and skipped. Known v1 gaps (don't
assume they work): data search, columnstore/XML/spatial indexes in Search, searching inside constraint definitions. Editor features get their connection from
`EditorConnection.Get(window)`: the query window's, switched by the last `USE` inside the `TextWindow` above the caret
(`SqlUseStatement`); `$DB$` in snippets stays the window's database.
