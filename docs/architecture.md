# Tiger — Architecture & Design

Tiger has two applications sharing a minimal library:

- **tiger**: live AzDO/Helix CLI queries and actions. No database, web host,
  configuration loading, polling or interactive menus. Running without arguments
  displays help. Existing GitHub integration remains in the dashboard; there is
  no new GitHub CLI command group.
- **dashboard**: localhost web command center with SQLite caching, background
  discovery/ingestion, analysis, health reports and GitHub agent tasks. Running
  without arguments starts the server; `--port` overrides the default 5199.
  Its only subcommand is `reset`.
- **Tiger.Core**: live-service clients, API models, authentication, rate limiting,
  JSON helpers and data-directory resolution. No dependency on either executable,
  ASP.NET, SQLite or the Copilot SDK.

The terminal UI and former `serve`, `config`, `status`, `poll`, `db` and `health`
commands are removed. Management features not already present in web pages are
deferred. `tiger helix console` remains: it retrieves remote work-item logs and
is unrelated to the removed terminal UI.

## Project layout and dependencies

```text
Tiger.slnx
src/
  Tiger.Core/          Shared live clients, types, credentials and JSON helpers
  Tiger/               tiger executable and live command handlers
    skills/            Single authoritative source of agent skills
  Tiger.Dashboard/     dashboard executable, reset and server startup
    Web/               Routes, Razor components and embedded CSS/JavaScript
    TigerRuntime.cs    Background-service composition and lifetime
    TigerDatabase.cs   SQLite schema and storage
    TigerConfig.cs     Configuration
    Investigation.cs   Shared filter, failure-detail and task-context logic
    AgentPrompts.cs    Noninteractive task-prompt construction/session parsing
    Build*.cs          Polling, ingestion, analysis, retention and backfill
  Tiger.Tests/         xUnit domain, CLI and web tests
  Scratch/             Development utility referencing Tiger.Core
```

CLI and dashboard reference core. Dashboard has a **build-only** reference to the
CLI to distribute it for agent skill execution, not a runtime assembly reference.
The CLI uses the regular .NET SDK; dashboard uses the Razor SDK and explicit
ASP.NET framework reference to avoid Web SDK URL/launch-setting defaults.
Namespaces follow project ownership: `Tiger.Core`, `Tiger`, `Tiger.Dashboard`.
User-facing executable/path names are lowercase.

## Dashboard hosting and lifetime

The ASP.NET Core host serves static SSR Razor Components and minimal APIs on
`127.0.0.1` only. It defaults to port 5199, fails if the port is occupied, and
does not honor configuration that could widen the binding. `/ready` returns
`200 ready` after the runtime starts, otherwise `503 not ready`.

`TigerRuntime` composes seven services: known issues, ingestion, analysis,
polling, health, retention and backfill. Discovery feeds ingestion, and completed
ingestion notifies analysis. One hosted-service adapter owns runtime lifetime.
Shutdown stops services in reverse order and disposes services/database, including
on partial startup failure. Accepted operations belong to the server process;
browser navigation/disconnection does not cancel them.

Canonical routes and typed query-string context support deep links and browser
history. Shared Razor components render investigation details. Status polls every
five seconds through `/status/entries?after={seq}` and retains 500 in-memory entries;
other pages refresh manually. Review/operation registries are process-local, not
durable across restart.

Test failure details offer **Analyze in Copilot**, which opens the GitHub Copilot
app's new-session page with an editable investigation prompt for the displayed
occurrence. It preselects the build's GitHub source repository when known and
otherwise leaves repository selection to the user. The launcher URL contains
failure identifiers and links, not errors, stack traces, or logs. The prompt asks
Copilot to fetch those separately using the Tiger skills available in that session.
Opening the link does not submit the prompt or create a Tiger agent task.

Build details render the complete analysis diagnosis inline as Markdown, including
linked known issues and recovery of legacy truncated diagnoses when the transcript
is available. Only the analysis list uses a short diagnosis preview.

Analysis transcripts preview the first 10,000 characters as Markdown by default.
For truncated transcripts, **Show all** loads the entire transcript inline without
a size cap or additional confirmation. The full-transcript download remains
available in both views; both retain the analysis log directory access restriction.

Request protections remain Host allowlisting, same-origin mutations, antiforgery,
no CORS and CSP. This is a local single-user application using server credentials,
not a remotely authenticated service. Never expose it through a proxy/tunnel.

## Data directory and ownership

`TigerEnvironment.GetConfigDirectory()` resolves `~/.tiger` or the full path in
`TIGER_HOME`. Dashboard data includes `config.json`, `tiger.db`, `health/`,
`analysis-logs/` and `agent-tasks/`; optional Helix credentials use `helix.txt`.

Server startup and reset acquire an exclusive `tiger.lock`. The best-effort
`tiger.owner.json` sidecar reports PID/mode/URL/start time; the lock is authoritative
and compatible with older Tiger service owners. Only one owner may use a data
directory at a time. Live CLI commands never open SQLite or take this lock.

Startup never reads terminal input. Invalid configuration or outdated schema
produces an actionable error without deleting data or substituting defaults for
an invalid JSON file. Missing configuration uses the existing initial defaults.
Help and reset do not load configuration or validate the old database schema.

### Named test sessions

`dashboard --session <name>` selects `<normal Tiger root>/sessions/<name>/`.
The normal root still honors `TIGER_HOME`. Names are lowercased portable ASCII
letters/digits/hyphens/underscores, begin with a letter or digit, and are limited
to 64 characters. They are shared across worktrees intentionally; the exclusive
directory lock prevents two revisions from owning the same session simultaneously.

Under that lock, first startup seeds only `config.json` and optional `helix.txt`
from the normal root (or saves default configuration if absent). Initialization
and port metadata live in `session.json`, written atomically. Completed
initialization is never repeated; interrupted initialization preserves existing
session files. Databases, polling state, reports, analysis logs and task artifacts
start fresh and remain under the selected directory.

The first host binds loopback port zero, letting Kestrel allocate a free port
without a probe/rebind race. After successful startup its actual port is persisted
and its actual URL published in ownership metadata. Restart reuses that port;
an explicit `--port` replaces it only after successful startup. Busy ports and
corrupt metadata fail explicitly, never causing silent port changes or resets.
Request Host filtering uses the actual local port for dynamic listeners; all
other request protections remain unchanged. Named sessions use distinct stable
antiforgery cookie names because cookies on localhost are not port-scoped.

Runtime context uses the selected directory explicitly. The process sets its
own `TIGER_HOME` for agent/CLI children, without modifying the caller's environment.
Agent context and data/health skills identify the effective database/report paths.
Named startup skips global Copilot skill registration and uses deployed skill
context; an experimental worktree must not modify the main session's global skills.
Azure/GitHub account authentication remains shared, and external actions remain
real. Ephemeral form tokens, active operations and reviews do not survive restart.

`dashboard reset --session <name>` deletes only the selected database and sidecars,
preserving all other session files, including its remembered port. It does not
seed a missing session or require valid config, metadata or schema. Schema
incompatibilities between revisions require another name or an explicit reset;
startup never migrates or deletes data automatically.

### Explicit database reset

`dashboard reset` acquires the same exclusive lock and deletes only `tiger.db`,
`tiger.db-wal` and `tiger.db-shm`. It never prompts. Configuration, credentials,
reports, logs and other artifacts are preserved, including references to old data.
The next normal dashboard startup recreates the database. An absent database is
a successful no-op; ownership conflicts and filesystem failures return nonzero.
Back up valuable data before invoking reset. Normal startup never resets it.

## Configuration and data window

```json
{
  "pollIntervalSeconds": 300,
  "backfillDays": 14,
  "sources": [
    {
      "organization": "dnceng-public",
      "project": "public",
      "repositories": ["dotnet/roslyn", "dotnet/runtime"]
    }
  ]
}
```

`backfillDays` governs backfill and retention. Retention runs at startup and every
15 minutes, deleting old builds and associated rows.

Web source edits save before publishing a copy-on-write source snapshot and
requesting backfill. Active passes retain their snapshot; later passes and known
issue refreshes see the new one. External edits are not hot-reloaded/merged:
restart after editing `config.json`; stale web writes are rejected.

The Configuration page presents General settings plus **Repositories** and
**Pipelines** list views. Pipelines are the existing organization/project
sources, not individual pipeline definitions. Repositories are source-scoped
filters. Add/Edit dialogs use Save/Cancel; deletes use impact confirmations.
Source edits preserve repository filters; repository moves/renames are validated
and saved as one change. Removing or moving a final filter warns that the
original source will monitor all repositories afterward.

Poll interval and ingestion/retention window can be saved together. The web
editor accepts whole-number poll intervals of 1-4,294,967 seconds (within
`Task.Delay` limits) and windows of 1-365,000 days (within date calculation
limits). Saved values apply on subsequent service passes; an active sleep is
not interrupted. Window changes request backfill, while interval-only edits do
not. Reducing the window is explicitly warned about because normal retention
can delete older cached builds and related data; saving never runs immediate
cleanup. The custom startup session name is explicit host metadata, displayed
read-only, and never inferred from paths or added to `config.json`.

The page remains static SSR with server-validated, antiforgery-protected POSTs.
A small embedded same-origin script upgrades server-rendered editors to native
modal dialogs, handling Escape cancellation and focus restoration. Without
JavaScript, requested editors remain visible with working forms and Cancel links.

## Ingestion queue status

Status reports unfinished detailed ingestion across all organizations/projects:
pending, running and awaiting retry, with abandoned builds reported separately.
Completed builds, including canceled builds completed at discovery, are excluded.
The ingestion worker reports initially and at most every ten seconds in its
existing loop, including unchanged/empty counts. Discovery/backfill messages use
"registered"; only completed detailed fetches use "ingested".

## Database and clients

AzDO build IDs are unique within an organization. Build-scoped data uses
`(organization, build_id)`; polling watermarks use `(organization, project)`.
The full schema and query examples remain in
`src/Tiger/skills/tiger-data/SKILL.md`. No schema/data migration is introduced by
the application split.

Live operations use `AzdoClient`/`HelixClient` directly; cached dashboard queries
use SQLite. The database runs `PRAGMA optimize` on open and after each retention
pass so the query planner has current statistics (`sqlite_stat1`); without them
it can choose a poor index (e.g. failure history took seconds). Queries should
still avoid per-row correlated subqueries over large tables so a fresh database
without statistics stays fast. `azdo download-dumps --run-id` resolves the run name through live,
build-scoped AzDO results in the selected organization/project, not SQLite.

Authentication is unchanged:

- AzDO: `DefaultAzureCredential` with the existing tenant.
- Helix: optional bearer token.
- GitHub: the user's `gh` CLI authentication.

## Agent integration and distribution

Build analysis and health reports use the Copilot SDK with Fusion and leave the
routing tier to the runtime. Agent task submission and live task snapshots use
`gh`; Tiger does not set a model for those tasks. Test/analysis task prompts
retain full diagnosis/failure context and exact review-before-submit behavior.
Confirming a review blocks the request until
`gh agent-task create` returns, then redirects to the agent page. Submission
duplicate protection and reviews
are process-local. Agent names continue to use the legacy `agent_tasks.test_name`
column; no schema rename is part of the split.

Skills are authored once under `src/Tiger/skills` and copied to application
outputs. Skills invoke the `tiger` command by name and assume it is available.
Dashboard references the CLI project so `tiger` is deployed side by side, and
prepends its own directory to PATH so agents it launches resolve that copy.
Publish preserves embedded web resources and the CLI.

The live CLI is also distributed as the `Basic.Tiger` NuGet global-tool package;
its installed command remains `tiger`. The tool includes `Tiger.Core`, runtime
dependencies and skill files, not dashboard or SQLite. The dashboard's side-by-side
CLI distribution is unchanged.

`.github/workflows/pr-validation.yml` validates builds, tests, package contents and
local tool installation for PRs and pushes. Successful push validation on `main`
also publishes using NuGet trusted publishing (GitHub OIDC). The version is the
latest `v*` Git tag with its patch incremented (`0.1.0` when none exists); each
publication creates its `v<version>` tag and GitHub release. See README for setup.

## Build and verification

Both apps target net10.0. Root `tiger.cmd/sh` and `dashboard.cmd/sh` update,
build and run their respective applications with argument/exit-code forwarding.
Direct `dotnet run --project src/Tiger` or `src/Tiger.Dashboard` avoids updating.

`dotnet test --nologo` runs the xUnit suite. TestServer/HtmlRenderer cover full
web output, request protections and service lifetimes. Reset tests use isolated
temporary directories; CLI tests ensure no dashboard configuration/database
dependency. Console rendering tests were removed with the terminal implementation;
domain tests extracted from mixed console classes remain.

The original web migration worksheet and parity evidence are preserved as
historical records in [web-command-center.md](web-command-center.md), not current
claims of terminal support.
