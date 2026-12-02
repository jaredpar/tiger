# Tiger — Architecture & Design

This file captures architecture decisions so work can resume across sessions/machines.

> **Implemented: `tiger serve` web command center.** The console and headless,
> localhost web entry points share one runtime. The approved worksheet, complete
> parity audit and controlled-integration limitation live in
> [web-command-center.md](web-command-center.md#cp14-parity-evidence).
> [README.md](../README.md#headless-serve) has run/support instructions.
> Parts of this file describe older goals (including MCP/reporting commands);
> they are not claims of delivered command-center features.
>
> Foundation decisions (CP01), detailed in
> [web-command-center.md § Foundation design](web-command-center.md#foundation-design-cp01):
> - **Hosting:** in-process ASP.NET Core hosts Razor Components (static SSR) and
>   minimal APIs. It binds `127.0.0.1` only, default port 5199, `--port` to
>   override, and fails fast if the port is busy.
> - **Ownership:** one service owner per data dir via an exclusive
>   `~/.tiger/tiger.lock`, taken by the dashboard, `serve` and `poll start`.
> - **Runtime:** a shared `TigerRuntime` owns all seven services; it is wrapped
>   by one `IHostedService` for `serve`.
> - **Headless startup:** `serve` never prompts and never deletes data.
> - **Navigation:** canonical routes plus typed query-string context feed shared
>   components.
> - **Live updates:** only Status polls (every 5s, `/status/entries?after={seq}`
>   returns new log entries as JSON for the same-origin `/status.js`); every
>   other page refreshes manually. An in-memory operation registry with
>   POST-redirect-GET handles request-independent work. SignalR is a possible
>   later refinement.
> - **Request protections:** Host allowlist, Origin check plus antiforgery on
>   POSTs, no CORS, CSP.
> - **Tests:** TestServer and `HtmlRenderer` with full-value assertions.

## What Tiger Is

A unified tool (`tiger.exe`) for managing CI/CD investigations. It:
1. Polls Azure DevOps pipelines for completed builds
2. Stores build/test results in a local SQLite database
3. Analyzes failures and matches known issues
4. Evaluates and stores repository/pipeline health reports
5. Provides console/web investigation, reviewed GitHub task submission and structured AzDO/Helix CLI commands

## Single Process Model

Each invocation selects a mode:
- **Console** (`tiger`, no arguments): Spectre dashboard and the shared runtime.
- **Web** (`tiger serve`): Kestrel/Razor static SSR and the same runtime, without
  terminal input or a browser requirement.
- **Poller** (`tiger poll start`): the existing smaller polling composition.
- **Query/action CLI** (`tiger azdo`, `tiger helix`, `tiger status`, etc.):
  runs the requested command and exits; no always-running HTTP/MCP server.

`TigerRuntime` composes known issues, ingestion, analysis, polling, health,
retention and backfill once. Discovery feeds ingestion, and completed ingestion
notifies analysis. Its owned lifetime stops/disposes all seven services and the
database, including on partial startup failure. Web work is process-owned rather
than request-owned; operation/review registries and Status history are not durable.
Only one console/web/poller service owner can use a data directory at a time.

Web configuration edits save before publishing a copy-on-write source list and
requesting backfill. An active pass keeps its snapshot; subsequent passes see the
new list, including periodic known-issue refresh. Externally edited configuration
is not merged or hot-reloaded; the web refuses to overwrite it until restart.

### Ingestion Queue Status

The dashboard's Status service log includes a worker summary of discovered builds
whose detailed ingestion is unfinished: pending, running, and awaiting retry.
Abandoned builds are reported separately because they require an explicit retry;
completed builds (including canceled builds marked complete at discovery) are excluded.
Counts come from SQLite across all organizations and projects, including builds
registered by polling, backfill, or a previous process.

The worker reports its initial queue state, then current counts during its existing
processing loop, throttled to at most once every 10 seconds. Unchanged counts and
empty queues are reported on the same schedule, without extra timer wakeups during
active ingestion or special handling when the queue drains.
Poller and backfill messages use "registered" for discovery; only
completion of the detailed data fetch is called "ingested".

## Naming Conventions

| Context | Style | Example |
|---------|-------|---------|
| Projects/Namespaces | PascalCase | `Tiger.Core`, `namespace Tiger.Core` |
| User-facing paths | lowercase | `~/.tiger/`, `tiger.exe` |
| Tool command | lowercase | `tiger` |
| Solution | PascalCase | `Tiger.slnx` |

## Command-Center Directory Layout

```
Tiger.slnx
src/
  Tiger/              — Single executable project: CLI + console + HTTP host
    Program.cs        — Entry point, CLI routing
    AzdoClient.cs     — HTTP client for AzDO REST API
    HelixClient.cs    — HTTP client for Helix API
    TigerUtils.cs     — Context/credential helpers
    TigerRuntime.cs   — Composition root/lifetime owner for the background services
    Commands/         — CLI handlers and Spectre console browsers
    Web/              — Host, routes, shared Razor views and embedded CSS/Status JS
    TigerDatabase.cs  — SQLite schema and query helpers
    TigerConfig.cs    — Configuration model and loading
    Build*.cs         — Polling, ingestion, analysis, backfill and retention services
  Tiger.Tests/        — xUnit test project
```

## Data Directory

All Tiger data lives in one directory returned by `TigerUtils.GetConfigDirectory()`:
`~/.tiger` by default, or the full path in the `TIGER_HOME` environment variable
when it is set (applies to every command). It holds `config.json`, `tiger.db`,
`health/`, `analysis-logs/` and the ownership files `tiger.lock` (held exclusively
by the dashboard, `tiger serve` or `tiger poll start`) and `tiger.owner.json`
(best-effort owner PID/mode/URL/start time). Paths below written as `~/.tiger`
refer to this directory.

## Configuration (`~/.tiger/config.json`)

```json
{
  "pollIntervalSeconds": 300,
  "backfillDays": 14,
  "sources": [
    {
      "organization": "dnceng-public",
      "project": "public",
      "repositories": ["dotnet/roslyn", "dotnet/runtime"]
    },
    {
      "organization": "devdiv",
      "project": "DevDiv",
      "repositories": ["dotnet/razor"]
    }
  ]
}
```

`backfillDays` is the single build-data window: backfills fetch this many days of builds,
and a background retention service runs at startup and every 15 minutes, deleting builds
older than the same window and their associated database rows.

## SQLite Schema (Multi-Org Aware)

Build IDs are unique within an organization in Azure DevOps.
All tables use `(organization, build_id)` as the key for build-scoped data.
`project` is stored as data but is not part of primary keys (except `poll_watermarks`
which is keyed by org+project since polling is per-project).

For the full schema with all tables, columns, indexes, and example queries,
see the agent skill file at `src/Tiger/skills/tiger-data/SKILL.md`.

## Data Access

`AzdoClient` provides all live AzDO REST API access. There is no abstraction layer —
consumers use `AzdoClient` directly. Cached data is queried directly from SQLite.

## Authentication

- **AzDO**: `DefaultAzureCredential` (tenant `72f988bf-86f1-41af-91ab-2d7cd011db47`)
- **Helix**: Bearer token from `~/.tiger/helix.txt`
- **GitHub**: User's `gh` CLI auth (invoked via process)

## Technology Stack

- .NET 10 (net10.0)
- `Microsoft.Data.Sqlite` for DB access
- `Microsoft.Extensions.Hosting` for BackgroundService + DI
- `ModelContextProtocol` for MCP server
- Kestrel (ASP.NET) for HTTP transport
- `Azure.Identity` for AzDO auth
- `tiger serve`: ASP.NET Core shared framework (Razor Components
  static SSR, minimal APIs); tests use `Microsoft.AspNetCore.TestHost`
- `Markdig` renders analysis diagnoses, transcripts and health reports in `tiger serve`
  (raw HTML disabled). Health's shared `DocumentView` adds source/rendered toggles
  and is reused for live agent logs. Read-only agent pages invoke `gh agent-task`
  asynchronously with bounded command timeouts; PR links open in the client browser.
  A shared web task composer reuses the console's prompt builders for test and
  analysis contexts, saves the exact reviewed prompt, and submits via host-owned,
  single-use operations. Browser navigation/disconnect does not cancel accepted
  submissions; returned sessions use existing SQLite agent-task tracking.

## Interactive Browser UI

The interactive browser (`BuildBrowser`, `TestBrowser`, etc.) follows a page-based
navigation model. Each page renders content and handles input, returning a `NavAction`
(Push, Back, or Replace).

### Hotkey Menus

**Hotkeys are always displayed at the bottom**, below all content. This applies to both
selectable lists and content displays.

#### Selectable Lists (Build list, Test list)

Use `BrowserUI.SelectWithEscape` with `extraKeys` for hotkey dispatch and the `hotkeys`
parameter for the bottom label:

```csharp
AnsiConsole.Clear();
AnsiConsole.MarkupLine("[bold underline]Builds[/]");
AnsiConsole.WriteLine();

// ... render any status/filter info ...

var hotkeys = "[blue]E[/] Edit filter   [blue]F[/] Filter menu   [blue]H[/] Help";
var selected = BrowserUI.SelectWithEscape("Select a build:", choices,
    extraKeys: new Dictionary<ConsoleKey, int> {
        { ConsoleKey.E, -5 },
        { ConsoleKey.F, -2 },
        { ConsoleKey.H, -3 },
    },
    useMarkup: true,
    hotkeys: hotkeys);

if (selected == -5) { /* handle E */ }
if (selected == -2) { /* handle F */ }
if (selected < 0) return NavAction.Back.Instance; // Esc or B
```

`SelectWithEscape` renders the hotkey label at the bottom: `"{hotkeys}   [blue]↑↓[/] Navigate  [blue]Enter[/] Select  [blue]Esc[/] Back"`.

#### Content Displays (Timeline/Jobs, Service Log)

Use a `while (true)` loop with `Console.ReadKey(true)`. Render all content first,
then the hotkey bar at the bottom:

```csharp
while (true)
{
    AnsiConsole.Clear();
    AnsiConsole.MarkupLine("[bold underline]Title[/]");
    AnsiConsole.WriteLine();

    // ... render content ...

    // Hotkey menu always at the bottom
    AnsiConsole.MarkupLine("  [blue]E[/] Errors only   [blue]T[/] Full messages   [blue]Esc[/] Back");

    var key = Console.ReadKey(true);
    if (key.Key is ConsoleKey.Escape or ConsoleKey.B)
        return NavAction.Back.Instance;
    if (key.Key == ConsoleKey.E)
        errorsOnly = !errorsOnly;
    if (key.Key == ConsoleKey.T)
        truncate = !truncate;
}
```

### Conventions

Build analysis details render the full Diagnosis section as Markdown, including
clickable terminal hyperlinks, and wrap/scroll it within the content pane. New
analyses retain the complete diagnosis in `diagnosis_summary`. For older analyses
with a 500-character summary, the detail view recovers matching full text from the
saved transcript when available; without that log, re-run the analysis to restore
the missing text.

Build analysis details expose `[A]gent Task`, using the same `AgentTaskPage`
component as test failure details. The task preview starts with the full diagnosis
(or known issues), omitting analysis metadata, with optional additional instructions appended
to the prompt. The repository is resolved from the build, and the user reviews the
saved prompt before confirming submission via `gh agent-task create`. Escape cancels
without submitting. Callers provide the repository, agent name, title, context, and
whether instructions are required; the shared page has no test- or build-specific
behavior. Test failure tasks retain their required instruction entry. Agent names
are stored through `InsertAgentTask` in the legacy `agent_tasks.test_name` column
for database compatibility; `session_id` remains the task's primary key.

Selectable list panels always truncate rows to the panel width, independently of
detail-view wrapping settings. Returning from a wrapped detail or log view keeps
list items on a single row so cursor movement and paging remain aligned.

- **Escape** and **B** always mean "go back"
- Toggle hotkeys show current action (e.g., `"[blue]E[/] Show all"` when errors-only is active,
  `"[blue]E[/] Errors only"` when showing all)
- Hotkey labels use format: `[blue]X[/] Label` separated by triple-space (`   `)
- Rendered terminal links use blue underlined OSC 8 markup via `BrowserUI.FormatLink(...)`
- Hotkey bar is always the last line rendered before waiting for input
- Indent hotkey bars with two leading spaces for visual alignment

## Current State (Before Changes)

- Solution: `Pipeline.slnx` with 4 projects
- Projects: `Pipeline`, `Pipeline.Core`, `Pipeline.Mcp`, `Scratch`
- Existing code: AzDO client, Helix client, MCP tools, CLI — all functional
- No SQLite, no poller, no config system yet
- MCP uses stdio transport (needs to become HTTP)
