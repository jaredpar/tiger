# Tiger web command center: migration worksheet

> **Historical migration record:** the CP00–CP14 migration below is complete.
> The subsequent application split replaced `tiger serve` with the independent
> `dashboard` executable and removed the terminal UI and old management commands.
> Only `dashboard reset` remains as a dashboard subcommand; no replacement management
> pages were added. Live commands remain under `tiger`. See the current
> [README](../README.md) and [architecture](architecture.md) for supported entry points.
> Console file paths, line numbers and parity requirements below describe the
> historical baseline, not the current source layout or supported console features.


## Goal and confirmed boundaries

Add `tiger serve`: a long-running, headless command center that runs the dashboard's
ingestion and triage systems and exposes their control interface in a browser.
Keep the structured CLI and existing console command center working. Retiring the
console is a later change, not part of this migration.

Confirmed with the user:
- This worksheet inventories existing screens/actions and their web equivalents.
  Foundation architecture (stack, hosting, ownership, lifetime, navigation,
  updates, protections, tests) is recorded in
  [Foundation design (CP01)](#foundation-design-cp01); feature-level design stays
  with each owning checkpoint.
- Initial access is localhost-only and single-user, using the server process's
  existing credentials. Remote access and multi-user authentication are deferred.
- Console and web remain alternative supported entry points. Simultaneous console
  and web operation against one active engine is not required.
- Reuse view components across navigation paths whenever practical. A view is
  customizable by its display context, not reimplemented for each entry point.
  Exceptions are allowed when justified by materially different behavior.

This document is the approved migration worksheet, preserved from the approved
plan. It is linked from [architecture.md](architecture.md) and [todo.md](todo.md).
It does not silently replace the older backlog in `todo.md`.
Implement one reviewed item at a time; stop for human review and do not commit
without explicit approval.

The original review protocol below records the CP00 plan. The user subsequently
authorized the remaining checkpoints one at a time in fresh nested sessions,
with a commit after passing tests and meeting requirements; clarifying decisions
still require their answer. CP14's external-integration decision and final
evidence are recorded in [CP14 parity evidence](#cp14-parity-evidence).

Implementation was organized through the checkpoints below, using one fresh
subagent for each checkpoint. The coordinator validates its result and presents
the checkpoint for human review before the next checkpoint starts. Approval of
this overall plan does not waive individual checkpoint reviews or authorize
commits.

## Evidence and current-state corrections

The running implementation, not aspirational documentation, defines parity.
`docs/architecture.md` and `docs/todo.md` contain historical descriptions that no
longer match parts of the source.

| Area | Source of truth |
|---|---|
| Current command routing and interactive startup checks | [src/Tiger/Program.cs](../src/Tiger/Program.cs) `:15`, `:22`, `:160`, `:190` |
| Main menu, service composition and service log | [src/Tiger/Commands/DashboardCommand.cs](../src/Tiger/Commands/DashboardCommand.cs) `:21`, `:82`, `:172` |
| Builds, filters and drill-down navigation | [src/Tiger/Commands/BuildBrowser.cs](../src/Tiger/Commands/BuildBrowser.cs) `:119`, `:332`, `:506`, `:740`, `:817`, `:933`, `:1013`, `:1211`, `:1272` |
| Cross-build test failures and filters | [src/Tiger/Commands/TestBrowser.cs](../src/Tiger/Commands/TestBrowser.cs) `:27`, `:99`, `:169`, `:210`, `:250`, `:356` |
| Shared failure data and task context | [src/Tiger/Commands/BrowserUI.cs](../src/Tiger/Commands/BrowserUI.cs) `:326`, `:531`, `:680` |
| Analyses, full diagnosis, transcripts and actions | [src/Tiger/Commands/AnalysisBrowser.cs](../src/Tiger/Commands/AnalysisBrowser.cs) `:27`, `:89`, `:229`, `:260` |
| Health state, publishing and historical runs | [src/Tiger/Commands/HealthCommand.cs](../src/Tiger/Commands/HealthCommand.cs) `:40`, `:82`, `:160`, `:216`, `:249` |
| Agent list, detail, logs and task submission | [src/Tiger/Commands/AgentBrowser.cs](../src/Tiger/Commands/AgentBrowser.cs) `:22`, `:108`, `:231`; [src/Tiger/Commands/AgentTaskPage.cs](../src/Tiger/Commands/AgentTaskPage.cs) `:9` |
| Configuration display and mutations | [src/Tiger/Commands/ConfigEditor.cs](../src/Tiger/Commands/ConfigEditor.cs) `:26`, `:76`, `:116` |

Important distinctions at the CP00 baseline (all migration work is now complete):
- No `serve` command or running web UI existed in the baseline routing.
- The default dashboard starts seven background services. `poll start` is a
  smaller composition and is not the parity baseline.
- Health is a report/state/run browser, not the interactive chat described in the
  old TODO. Do not add a chat feature under the guise of parity.
- Jobs displays cached timeline issues grouped by job, not a complete live
  pipeline timeline. Helix views show failure-associated items, not all Helix jobs.
- Known issues appear within analysis results; there is no standalone known-issue
  management screen.
- Pipeline retry, general artifact/dump download and database deletion are CLI
  capabilities, not console pages. They stay available through the CLI; adding
  web interfaces for them is separate scope.

## Common web interaction model

Proposed equivalents, subject to feature-level design when implementing:
- Persistent navigation: Builds, Tests, Health, Analysis, Agents, Configuration,
  Status. The landing page replaces the main-menu launcher; summary cards are
  optional, not a new reporting requirement.
- Title pane becomes page title plus breadcrumbs. Content pane becomes the page
  body. Command pane becomes visible links, buttons and contextual actions.
  Do not reproduce the terminal's fixed grid or require keyboard shortcuts.
- Give detail pages stable, bookmarkable identities and use normal browser
  back/forward. Preserve list filters, position and build next/previous context
  across drill-down navigation.
- Use query parameters for shareable filters. Any remembered defaults should be
  browser-local rather than overwriting the console's filter JSON on every edit.
  Keep the existing filter syntax and matching semantics available.
- Render actual data, not captured Spectre markup. Preserve branch simplification,
  useful status labels, Markdown links and readable long text.
- Distinguish loading, genuinely empty, filtered-empty, ingesting, missing/expired,
  disconnected and failed states. Retention may remove data behind an open tab.
- Updates must not reset scroll position, selection or an in-progress form.
  Closing a tab must not stop background services or already accepted operations.
  Only Status polls; other pages refresh manually. See
  [Foundation design (CP01)](#foundation-design-cp01).
- Replace host-local `file://` links with controlled report/log access, not an
  arbitrary filesystem browser. External links open in the user's browser, not
  by launching a browser on the server.
- Keep server credentials server-side. Localhost is not permission to accept
  cross-origin mutations: protect state-changing requests, safely render untrusted
  logs/Markdown and constrain supported link/file targets.
- Replace Quit with normal browser tab closure. Stop the server through its
  process lifetime/Ctrl+C; do not introduce a browser shutdown action for parity.

## Shared views and contextual composition

Component reuse is a design and review requirement, not just an implementation
optimization. The screen inventory below describes reachable experiences, not
separate view implementations. Routes and page containers resolve identity/data
and provide navigation context; shared components own the actual presentation
and interactions for that experience.

For example, navigating from a build's failed tests or from the global Tests
list must render the same test-failure detail component. Context can supply the
originating build/run, breadcrumbs, return/list position, selected occurrence
versus latest-failure mode, and available actions. It must not produce separate
copies of the error, stack trace, Helix metadata or task-creation UI.

| Shared view / component family | Consumers | Context-dependent differences |
|---|---|---|
| Test-failure detail | Build failed-test drill-down and global Tests drill-down; any later failure entry points | Selected failure identity, explicitly labeled latest/occurrence scope, originating build/run, breadcrumbs, return target and action availability. |
| Build summary/table and build detail | Builds list, test failure history, analysis-to-build navigation | Supplied rows/columns, filter/list context, next/previous navigation and capabilities. Every build-detail entry point uses the same detail view. |
| Helix work-item summary/detail and file links | Build Helix section, failure detail and dedicated work-item view | Compact versus expanded presentation and originating build/test links; shared deadletter, exit-code and file-link presentation. |
| Analysis detail and diagnosis | Analysis list drill-down and build Analysis section/link | Standalone versus embedded presentation, originating build and available queue/re-run actions; one diagnosis/known-issue presentation. |
| Agent-task composer | Test failure and build analysis actions | Repository/title/context and required versus optional instructions; one exact-prompt preview, submission and result workflow. |
| Markdown/source and transcript viewer | Health current state, health run detail, analysis logs and agent logs | Content source, supported source/rendered modes, size/loading behavior and surrounding actions. Share rendering/view controls, not unrelated data-fetching semantics. |
| Filter editor and common list controls | Builds and Tests; related lists where appropriate | Field definitions, supported operators, help and defaults; share common mechanics without erasing domain-specific matching behavior. |
| Status/error/empty-state and operation feedback | All pages with asynchronous data/actions | Domain labels and supported actions; consistent loading, accepted/running/result/error and reconnect presentation. |

Implementation rules:
- Before adding a view, identify its existing or planned shared owner and extend
  that component when appropriate. Keep data selection and navigation context
  distinct from display choices and permitted actions.
- Use small, explicit context/options and composition points rather than
  duplicating markup, branching on the caller's route name, or creating a large
  universal component with unrelated flags. Client-side action visibility does
  not replace server-side capability checks.
- Share the underlying query/action behavior too where it represents the same
  operation; do not wrap duplicated domain logic in superficially shared markup.
- Reuse applies within the web interface. Share domain behavior with the console
  where practical, but do not force browser and Spectre rendering through a
  common presentation abstraction.
- A separate implementation is acceptable for genuinely different semantics or
  interaction needs. Document the reason in the owning item's review and reuse
  its common subcomponents; a different navigation path alone is not a reason.
- Define components as their first consumer is implemented, then reuse them in
  later consumers. Do not build an unused generic component framework up front.

### Shared component ownership

Derived from the checkpoint tables below. The introducing checkpoint owns the
component family; later checkpoints extend and reuse it rather than duplicating it.

| Shared view / component family | Introduced by | Must be reused by |
|---|---|---|
| Status/error/empty-state and operation feedback | CP04 (web shell common states) | All later checkpoints (CP05-CP14) |
| Build summary/table and build detail | CP06 (BLD-1..3) | CP07 (test failure history), CP09 (analysis-to-build navigation) |
| Filter editor and common list controls | CP06 (BLD-2) | CP07 (TST-2) |
| Test-failure detail | CP07 (BLD-4, TST-3) | CP12 (task-creation action on test failures) |
| Helix work-item summary/detail and file links | CP08 (BLD-6, HLX-1) | Build Helix section and failure-detail entry points (both in CP08) |
| Analysis detail and diagnosis | CP09 (BLD-7, ANL-2) | Build Analysis section and Analysis list (both in CP09); CP12 (analysis task action) |
| Markdown/source and transcript viewer | CP09 (`MarkdownView`, first consumer: ANL-4 transcript); CP10 adds `DocumentView` for rendered/source controls | CP10 (HLT-2, HLT-4), CP11 (AGT-3) |
| Agent-task composer | CP12 (AGT-4) | Test-failure and analysis entry points (both in CP12) |

## Screen and action worksheet

All rows have implementation and final evidence in
[CP14 parity evidence](#cp14-parity-evidence). IDs are stable work-item references,
not a requirement to build one route or component per row. Shared workflows are
implemented once.

| ID | Console surface and current behavior | Proposed web equivalent / parity acceptance |
|---|---|---|
| NAV-1 | Main menu launches seven areas; Quit ends the process. | Landing page and persistent navigation to all seven areas; breadcrumbs and browser history work. Closing the page leaves ingestion/triage running. |
| BLD-1 | Latest 50 cached builds; result, pipeline, branch/PR, finish time and ingestion indicators. Selecting opens detail; displaying incomplete builds prioritizes ingestion. | Build table with the same information and scoped links. The first column is **Build ID** and shows only the ID link; hovering over it shows **Build Number:** followed by the build number. Preserve prioritization without repeatedly enqueueing work on every refresh. Show ingestion progress distinctly from build outcome. |
| BLD-2 | Quick expression, field-by-field filter menu, clear and help. Fields: repository, definition, build ID, result, kind, branch, PR. Contains/wildcards by default; trailing `!` means exact; fields combine with AND. Filter saved on disk. | Expression input and equivalent filter controls/help; URL round-trip preserves semantics. Clear and empty-state recovery work. Browser preferences do not unexpectedly mutate console preferences. |
| BLD-3 | Build detail: number/ID, pipeline, result, repository, branch, PR title/author/link, finish time, AzDO link, failed jobs/tests and Helix summary. Next/previous follows the selected build list. | Build overview with linked Tests, Jobs, Helix and Analysis sections/tabs. Keep full identities and list-context navigation; distinguish missing detail from successful/no-failure results during ingestion. |
| BLD-4 | Build's failed tests grouped by run; select a test. | Failed-tests section grouped by run, counts and links into shared test detail; retain originating build/run context. No claim to show passing tests. |
| BLD-5 | Jobs groups cached errors/warnings by job; errors-only toggle, truncate toggle, scrolling. At most ten visible issues per job. | Grouped job-issue viewer with severity filter, wrap/expand and access to remaining cached messages rather than an unexplained cut-off. Not a new live timeline browser. |
| BLD-6 | Build's failed Helix work items: job/work-item identity, exit code/deadletter, console links; current view limited to 30. | Failure-associated Helix section with clear deadletter state and console links. Make limits explicit and provide navigation/expansion if more results exist. |
| BLD-7 | Analysis opens existing result, or asks to queue analysis when none exists and the service is available. | Link to analysis detail or explicit Queue analysis action; show accepted/running/completed/failed state and explain unavailable actions. |
| TST-1 | Top 50 distinct failing test names across builds, ranked by failing-build count; select detail. | Failure table with counts and links, explicit result-window/limit semantics and unambiguous source identity. Preserve failure-focused scope. |
| TST-2 | Filters: test name, repository, definition, kind, PR and show/hide Helix work-item pseudo-tests (off by default); quick expression, menu, clear/help. Test-name patterns allow inclusion/exclusion, including `Foo,!Bar,!Baz`. | Filter controls/expression and help with matching parity, URL persistence and default Helix exclusion. Preserve both inclusion and exclusion behavior. |
| TST-3 | Shared failure detail: latest failing build/run, failing-build count, branches, error, stack, Helix metadata/links and deadletter banner. Used from both Builds and Tests. | One reusable detail experience, full error/stack access and wrap control; links to latest failure, related builds, Helix and task creation. Clearly label latest failure versus the originating occurrence. |
| TST-4 | Builds with this failure (latest 30); selecting enters full build detail. | Linked failure-history table with source identity, result, pipeline, PR and finish time; return retains previous filters/context. |
| HLX-1 | Shared work-item detail: deadletter warning, job/work-item, console URL and cached file links; available from both failure browsers. | Shared Helix work-item page/section with the same diagnostics and file links. Missing metadata/files is explicit; general live Helix browsing is not implied. |
| ANL-1 | Latest 50 analyses with status, pipeline/build, category and diagnosis preview. | Analyses table with equivalent statuses and detail links, refresh/progress behavior and a meaningful no-analyses state. |
| ANL-2 | Analysis detail: org/project, build/branch, status, category/confidence, timestamps, full Markdown diagnosis or linked known issues. Legacy truncated diagnoses can be recovered from transcripts. | Readable Markdown detail with linked known issues/build and complete available diagnosis, including existing recovery behavior. Distinguish absent data from incomplete/running work. |
| ANL-3 | Re-run; Force full; open build; create agent task. | Explicit actions preserving normal versus force-full semantics; do not couple costly jobs to page loads. Accepted job state remains observable after navigation. Share the task composer with test failures. |
| ANL-4 | Full analysis log viewer reads a local transcript; display cuts off at 10,000 characters and suggests opening the local file. | Controlled transcript viewer plus full-content access/download; missing log and large-log behavior are explicit. Do not retain an inaccessible server-local file link. |
| HLT-1 | Repository/pipeline combinations discovered from saved health runs. | Health index of available repository/pipeline reports, including the no-reports-yet state. No new chat workflow. |
| HLT-2 | Current state-of-the-build Markdown; raw/rendered toggle; Re-run, Gist and View runs. | Current report page with rendered/source toggle, run-history link and asynchronous re-evaluation feedback. Retain the report while evaluation runs. |
| HLT-3 | Gist uploads current health state using `gh gist create --public`. | Explicitly labeled Publish public gist action, preview/confirmation before publication, returned clickable URL, and clear permission/error feedback. Do not silently change publication visibility. |
| HLT-4 | Historical runs newest first; each run opens its stored log with rendered/raw Markdown toggle. | History list and stable run-detail links with rendered/source views; missing/retained-away files get an explicit message. Report discovery still respects the existing filesystem-backed store. |
| AGT-1 | Live `gh agent-task list` (limit 30), task state/repo/PR and Tiger-submitted marker; manual refresh. | Agent-task list with refresh and loading/error states; distinguish live GitHub state from Tiger's local tracking. Explain external-tool/authentication failures rather than showing an empty list. |
| AGT-2 | Task detail: name, state, repo, session, timestamps, PR/state and Tiger origin; refresh, open PR, view logs. | Task detail, direct PR hyperlink in the client browser, refreshed state and a linked log view. No task cancellation/editing features are implied. |
| AGT-3 | Logs fetched live with `gh agent-task view --log` and rendered as Markdown. | Readable log page with explicit unavailable/error states and safe rendering; it need not stream if the backing command returns a snapshot. |
| AGT-4 | Shared task creation from test failure or analysis: resolve repo; show context; collect instructions; save prompt; user reviews file; confirm/cancel; submit with `gh`; track returned session ID. Test instructions required; analysis instructions optional. | Shared composer showing repository and exact final prompt for review, required/optional instruction rules, explicit submit/cancel and duplicate-submit protection. Save the reviewed prompt server-side, show result/link and retain Tiger tracking. Never require the browser user to open a server-local file. |
| CFG-1 | Read config path, poll interval, ingestion window and sources with repo type/repositories; empty repo list means all repositories. | Configuration page showing the same settings and semantics. Poll interval/window are read-only for parity: the current console does not edit them. No credential editor. |
| CFG-2 | Add/delete source; add/remove repository; set source type GitHub/TfsGit; source selection, duplicate checks and type-specific repo prompts. Each change saves config; leaving the editor requests backfill if changed. | Validated forms with clear save/cancel and removal consequences, duplicate handling, supported repo types and explicit all-repositories semantics. Successful changes reach running services and request backfill without relying on navigating away. Protect against stale concurrent tab edits. |
| OPS-1 | Status is a live in-memory service-log tail (500 retained entries); all vs warning/error filter, scroll and jump-to-latest, paused auto-scroll while scrolled back. | Live log viewer with the same severity grouping, timestamps/service/message, follow/pause/latest controls and reconnect feedback. Label bounded, process-local history; durable logging is not a parity requirement. |

## Background/runtime worksheet

| ID | Required behavior for `tiger serve` | Evidence / completion criterion |
|---|---|---|
| RUN-1 | Share the complete service composition between dashboard and server rather than cloning it. | `DashboardCommand.cs:21-79`: skills registration, shared config/DB/credential context, client factory and service log; ingestion, known issues, analysis, polling, health, retention and backfill all run. |
| RUN-2 | Preserve discovery -> ingestion -> analysis wiring and scheduling. | Poller feeds `InsertBuildsAsync`; ingestion emits `OnBuildIngested` to analysis. Keep current auto-triage eligibility and manual-request behavior. Server runs without any connected page. |
| RUN-3 | Preserve continuous maintenance and configuration effects. | Startup backfill/config-change requests, periodic polling/known-issue/health work and retention remain active. Preserve the ingestion window, retry/priority semantics and cached data. |
| RUN-4 | Use one service owner per data directory across alternative console/server modes. | Do not accidentally run duplicate pollers/agents against the same DB. Decide and document the process-ownership guard during foundation implementation; simultaneous interfaces are not required. |
| RUN-5 | Headless startup and reliable process shutdown. | No console reads/confirmation prompts on `serve`, including shared configuration/schema checks in `Program.cs`. Invalid configuration/outdated schema produces actionable errors, not implicit data deletion. Ctrl+C/startup failure stops and disposes every started service, including health and known-issue workers. |
| RUN-6 | Host web-triggered long-running work independently of browser requests. | Analysis, health re-evaluation, GitHub task submission and gist publication expose truthful acceptance/result/errors; refresh/disconnect must not repeat submissions or kill accepted work. Choose minimum necessary operation tracking during implementation. |

## Semantic traps to resolve in the owning work item

These are not a request for a broad data-model rewrite:
- Test drill-down currently loads the latest failure by org/project/test name,
  even from an older build. Label this explicitly and preserve the originating
  occurrence as context; decide whether an occurrence-specific view is needed
  before implementing TST-3.
- The global test list groups by name and selects representative org/project
  values. A web identity cannot safely be just the display name. Resolve scoped
  versus aggregate identity in TST-1/TST-3 without silently changing counts.
- Health reports are keyed/discovered through repository/pipeline directories.
  Define safe stable web identifiers and collision handling without pretending
  they already have org/project-backed database IDs.
- Console limits (50 builds/tests/analyses, 30 related builds/tasks, limited Helix
  summaries, ten timeline messages, truncated errors/stacks/logs) are presentation
  limits, not totals. Decide paging/expansion per page, show any remaining cap,
  and do not advertise unseen data as exhaustive.
- Extract data queries/actions and full-diagnosis recovery where needed; reuse
  behavior without depending on `Console.ReadKey`, Spectre renderers or
  `HealthCommand` creating a separate evaluator instance per web request.
- Browser-controlled requests introduce concurrency absent from the blocking
  menu loops. Coordinate configuration mutation, health reruns and submissions
  with scheduled workers; do not launch duplicate evaluators per page.

## Worksheet ID ownership

Derived from the checkpoint tables below. CP14 audits every ID against delivered
behavior.

| ID | Owning checkpoint(s) | Notes |
|---|---|---|
| NAV-1 | CP04 | |
| BLD-1 | CP06 | |
| BLD-2 | CP06 | |
| BLD-3 | CP06 | |
| BLD-4 | CP07 | |
| BLD-5 | CP08 | |
| BLD-6 | CP08 | |
| BLD-7 | CP09 | |
| TST-1 | CP07 | |
| TST-2 | CP07 | |
| TST-3 | CP07, CP12 | Failure detail in CP07; task-creation link completed in CP12. |
| TST-4 | CP07 | |
| HLX-1 | CP08 | |
| ANL-1 | CP09 | |
| ANL-2 | CP09 | |
| ANL-3 | CP09, CP12 | Re-run/force-full/open build in CP09; create-agent-task action in CP12. |
| ANL-4 | CP09 | |
| HLT-1 | CP10 | |
| HLT-2 | CP10 | |
| HLT-3 | CP10 | |
| HLT-4 | CP10 | |
| AGT-1 | CP11 | |
| AGT-2 | CP11 | |
| AGT-3 | CP11 | |
| AGT-4 | CP12 | |
| CFG-1 | CP13 | |
| CFG-2 | CP13 | |
| OPS-1 | CP05 | |
| RUN-1 | CP02 | |
| RUN-2 | CP02 | |
| RUN-3 | CP02, CP03 | Shared lifetime in CP02; hosting portions in CP03. |
| RUN-4 | CP01, CP03 | Process-ownership guard designed in CP01; implemented in CP03. |
| RUN-5 | CP02, CP03 | Shutdown/disposal in CP02; headless startup and startup errors in CP03. |
| RUN-6 | CP09, CP10, CP12 | Analysis (CP09), health/gist (CP10) and task submission (CP12). Minimum operation tracking is chosen in each implementing checkpoint. |

## Foundation design (CP01)

Decided with the user during CP01. These choices bind CP02 onward; feature-level
details (exact routes, paging, Markdown library, per-operation tracking) remain
with the owning checkpoint. Nothing here adds user-visible features beyond the
worksheet.

### Stack and hosting

- ASP.NET Core hosted **in-process inside `tiger.exe`** (single `Tiger` project;
  the csproj moves to `Microsoft.NET.Sdk.Web`, or adds the Razor SDK, when CP03/CP04
  need it). No separate web project, process or frontend build.
- UI: **Razor Components with static server-side rendering** (no interactive
  Blazor circuits, no WebAssembly) for pages and shared views; **minimal API
  endpoints** for mutating actions, fragments and readiness. The only script is
  a small hand-written JS file for Status polling. There are no third-party
  browser assets and no npm.
- Razor components take explicit parameters, which is how shared views receive
  display context (see navigation contract below).

### Binding and port

- Listen only on **`127.0.0.1`**; never wildcard, `0.0.0.0`, `[::1]` or a
  `localhost` resolution-dependent binding.
- Default port **5199**; `tiger serve --port <n>` overrides it. No `config.json`
  setting.
- If the port is in use, **fail fast** with an actionable error and non-zero exit;
  never fall back to another port (keeps bookmarks and deep links stable).
- Print the actual URL on startup.

### Process-ownership guard (RUN-4)

- One service owner per data directory (`TigerUtils.GetConfigDirectory()`,
  normally `~/.tiger`). Before starting any service, the owner opens
  `<data dir>/tiger.lock` exclusively (`FileShare.None`) and holds it for the
  runtime's lifetime. The OS releases it on exit or crash, so there is no
  stale-lock recovery.
- After acquiring, the owner writes best-effort metadata (PID, mode
  `dashboard`/`serve`/`poll`, URL when serving, start time) to a sidecar
  `<data dir>/tiger.owner.json`. The lock, not the sidecar, is authoritative; the
  sidecar only improves the error message.
- Takes the lock: the interactive dashboard (`tiger`), `tiger serve` and
  `tiger poll start` (it runs a poller against the same DB). A conflicting
  process exits non-zero with e.g. "Tiger serve (PID 1234,
  http://127.0.0.1:5199) already owns ~/.tiger". Commands that do not start
  services (`azdo`, `helix`, `status`, `config`, `db`, `health`) do not take it.
- Designed here; implemented in CP03.

### Service lifetime (RUN-1, RUN-2, RUN-3, RUN-5)

- CP02 extracts one **`TigerRuntime`** composition root from
  `DashboardCommand.ExecuteAsync`. It owns the shared context (config, DB,
  credential), skills registration, `AzdoClientFactory`, `ServiceLog` and all
  seven services, plus the existing wiring:
  1. `KnownIssueService`
  2. `BuildIngestionService` (`OnBuildIngested` → analysis)
  3. `BuildAnalysisService`
  4. `BuildPoller` (`OnNewBuilds` → `ingestion.InsertBuildsAsync`)
  5. `HealthAgentService`
  6. `BuildRetentionService`
  7. `BuildBackfillService`
- Services keep their existing `Start()` / `StopAsync()` / `Dispose()`; no
  rewrite to `BackgroundService` and no per-service hosted services.
- `TigerRuntime.StopAsync` stops **all seven** in reverse start order, then
  disposes them. This closes today's gap where the dashboard `finally` does not
  stop `KnownIssueService` or `HealthAgentService`. If startup fails partway, the
  runtime stops whatever already started.
- CP02 implementation notes: `TigerRuntime.Create()` builds the context and
  registers skills; `StartAsync()` starts the services and is single-use. An
  internal constructor takes a `TigerContext` plus an optional per-service
  lifecycle hook so tests can observe start/stop/dispose and inject start
  failures without touching the user profile. `HealthAgentService` and
  `BuildAnalysisService` accept an optional data directory, which the runtime
  passes from the context. After stopping and disposing all services, the
  runtime disposes its owned `TigerDatabase` (clearing pooled SQLite connections
  and their file locks), on both normal shutdown and failed startup. Stop/dispose
  failures are logged to `ServiceLog` and do not prevent the remaining cleanup.
- The console dashboard uses `TigerRuntime` directly. `tiger serve` registers it
  as a DI singleton behind **one `IHostedService` adapter**. The adapter starts the
  runtime only after Kestrel is listening, so a busy port never starts workers.
  Ctrl+C or host shutdown stops the runtime before the process exits.
- No new restart or supervisor behavior. Per-service error handling stays as
  today and reports through `ServiceLog`. Workers run with or without connected
  pages.

### Headless startup (RUN-5)

- `tiger serve` never reads stdin. The shared `Program.cs` checks become
  mode-aware (CP03):
  - Invalid `config.json`: print the path and JSON error, exit 1. Do not fall
    back to defaults.
  - Outdated DB schema: print existing/current versions and "run `tiger`
    interactively to rebuild", exit 1. **Never delete** `tiger.db` or the
    health/analysis artifacts.
  - Missing `sqlite3`/`gh`: stays a warning, as today.
- The interactive dashboard and other commands keep their current prompts.
- Startup order for `serve`: checks, then ownership lock, then bind port, then
  start runtime. A failure at any step releases what was acquired.

### CP03 implementation notes

- **SDK:** `Tiger.csproj` stays `Microsoft.NET.Sdk` and adds
  `<FrameworkReference Include="Microsoft.AspNetCore.App" />`. This is the
  minimal option: it avoids the Web SDK's appsettings/launchSettings conventions
  (which could otherwise widen binding) and the now-redundant
  `Microsoft.Extensions.Hosting` package reference was removed. CP04 may switch to
  `Microsoft.NET.Sdk.Web`/Razor SDK when components arrive.
- **Pipeline:** `ServeHost.Build(port, runtimeFactory, configureWebHost)` is the
  single pipeline builder used by `tiger serve` and by TestServer tests. It uses
  `WebApplication.CreateEmptyBuilder` (no configuration sources), Kestrel core
  with an explicit `Listen(IPAddress.Loopback, port)` and
  `PreferHostingUrls = false`, so `ASPNETCORE_URLS`, `urls` and `Kestrel:Endpoints`
  cannot widen the binding.
- **Readiness:** `GET /ready` returns `200 text/plain "ready\n"` while
  `TigerRuntime.IsRunning`, otherwise `503 "not ready\n"`. No other routes.
- **Hosted adapter:** `TigerRuntimeHostedService` (`IHostedLifecycleService`)
  creates and starts the runtime in `StartedAsync`, after Kestrel is listening,
  so a bind failure never creates or starts the runtime; `StopAsync` stops it.
- **Ownership:** `TigerOwnershipLock` implements RUN-4. The conflict message is
  `Tiger {mode} (PID {pid}[, {url}]) already owns {dir}. Stop it before starting
  the dashboard, serve or poll.`; a missing or unreadable sidecar yields
  `Another Tiger process already owns {dir} (owner details unavailable). ...`.
  Disposing deletes the sidecar and releases the lock (`tiger.lock` itself stays).
- **Startup checks:** moved from `Program.cs` to `StartupChecks`; serve mode is
  detected when the first non-option argument is `serve`.
- **`TIGER_HOME`:** overrides the data directory for every command (full path,
  created if missing). Used for isolated real-process verification.

### CP04 implementation notes

- **SDK:** `Tiger.csproj` uses `Microsoft.NET.Sdk.Razor` (not the Web SDK) plus
  the existing `Microsoft.AspNetCore.App` framework reference. This compiles
  `.razor` components without appsettings/launchSettings-driven binding.
  `StaticWebAssetsEnabled` and `ScopedCssEnabled` are off. The only stylesheet,
  `src/Tiger/Web/tiger.css`, is an embedded resource served from `GET /tiger.css`.
  This makes `dotnet run` and the packed tool identical (verified by packing,
  installing to a tool path and requesting `/tiger.css`). The Razor SDK treats
  project `.json` files as content, so `Properties/launchSettings.json` is
  removed from `Content` to keep it out of the package. No JavaScript.
- **Rendering:** pages are static SSR Razor components (`src/Tiger/Web/Components`).
  They are returned from minimal API endpoints as `RazorComponentResult` with an
  explicit status code, rather than through `MapRazorComponents`/Router. This
  keeps status codes and methods explicit per route. It also avoids the Blazor
  form-POST endpoint and any `blazor.web.js` dependency. Each page wraps
  `ShellLayout` explicitly; there is no `@layout`/Router. Later checkpoints add
  pages the same way.
- **Routes (CP04):**

  | Route | Methods | Result |
  |---|---|---|
  | `/` | GET, HEAD | 200 landing page: branding, services-running note, links to the seven areas |
  | `/builds`, `/tests`, `/health`, `/analysis`, `/agents`, `/config` and any `/{area}/...` deep link (`/status` and `/builds` were also listed here until CP05 and CP06 replaced them; see [CP05 implementation notes](#cp05-implementation-notes) and [CP06 implementation notes](#cp06-implementation-notes)) | GET, HEAD | 200 "not available yet in the web command center" state naming the console dashboard (`tiger`, after stopping `tiger serve`) |
  | `/tiger.css` | GET, HEAD | 200 `text/css` |
  | `/ready` | GET | Unchanged from CP03 |
  | Anything else | GET, HEAD | 404 not-found state in the layout |
  | Unhandled exception | any | 500 generic error state; the exception is written only to the service log (`Web`) |

  Unbuilt areas and their deep links return 200 with the explicit
  unavailable page (user decision). These are browser views, so the page
  itself, rather than the status code, makes clear that the page is unfinished.
  It is never success-shaped. Codes such as 501 are reserved for a possible
  future web API. Each area checkpoint replaces these routes with real ones;
  unknown identities then become explicit not-found states.
- **User-confirmed CP04 decisions:** (1) pages are minimal-API
  `RazorComponentResult` endpoints, not `MapRazorComponents`/Router; (2) unbuilt
  pages return 200 with the unavailable state; (3) antiforgery keys are
  in-memory only; (4) protection rejections are plain text; (5)
  `Referrer-Policy: same-origin`.
- **Shared state family:** `StateNotice` (`StateKind.Unavailable`, `NotFound` and
  `Error`) is the CP04 member of "Status/error/empty-state and operation
  feedback". Loading, empty, disconnected and operation-progress variants are
  added by their first consumer. Request-protection rejections are plain text.
- **Request protections (exact rules, in pipeline order):**
  1. Every response (including `/ready`, rejections and errors) carries
     `Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'`,
     `X-Content-Type-Options: nosniff` and `Referrer-Policy: same-origin`.
     `same-origin` is used instead of `no-referrer` because browsers send
     `Origin: null` on form POSTs when the policy is `no-referrer`, which would
     break the Origin check. External links still receive no referrer.
  2. `Host` must be exactly `127.0.0.1:{port}` or `localhost:{port}`
     (case-insensitive; on port 80 the bare names too, since browsers omit the
     default port). Otherwise the result is `400 "invalid host\n"`.
  3. The method must be GET, HEAD or POST. Otherwise the result is
     `405 "method not allowed\n"` with `Allow: GET, HEAD, POST`; this includes
     OPTIONS preflights. A POST to a GET-only route gets 405 from routing.
  4. Each POST must pass a same-origin check. At least one of `Sec-Fetch-Site`
     or `Origin` must be present. When present, `Sec-Fetch-Site` must be exactly
     `same-origin`, and `Origin` must equal `http://{Host}`. Otherwise the result
     is `403 "cross-origin request rejected\n"`. The POST must then carry a valid
     ASP.NET Core antiforgery token; otherwise the result is
     `400 "antiforgery token missing or invalid\n"`. These checks run globally,
     so every later mutation endpoint is covered without opting in. Mutation
     endpoints must still re-check capability server-side.
  5. No CORS services or headers. Data-protection keys are ephemeral (in memory),
     so nothing is written to disk and tokens expire when the process restarts.
- **Safe rendering:** all text goes through Razor encoding; `MarkupString` is not
  used. Pages and the layout use ASCII text only.
- **View context (conventions in use):** `NavigationContext.Parse(from)` accepts
  only safe local paths. A safe path starts with a single `/` (not `//` or
  `/\`), contains no `\`, whitespace or control characters, is at most 2048
  characters, and parses as a relative URI. Anything else falls back to the
  default breadcrumbs `Tiger > Area [> item]`. A same-area `from` becomes the
  area crumb's link; a `from` in another area inserts that area as an origin
  crumb. Return paths are only rendered as `href`s and never used as redirect
  targets, so there are no open redirects. Nav links mark the current area with
  `aria-current="page"`.
- **Test hook:** `ServeHost.Build(..., configureEndpoints)` takes an optional
  `Action<WebApplication>` that runs after the shell routes are mapped.
  `WebShellTests` uses it to add test-only token, POST and throwing endpoints; no
  fake mutation ships. TestServer clients set `BaseAddress` to
  `http://127.0.0.1:{port}/`, because the Host allowlist rejects TestServer's
  default `localhost` host.

### CP05 implementation notes

- **Routes (CP05):** all routes sit behind the CP04 request protections (Host
  allowlist, method filter, security headers). Other areas still return the
  CP04 unavailable page.

  | Route | Methods | Result |
  |---|---|---|
  | `/status` (also `/status/`) | GET, HEAD | 200 Status page with the current history rendered server-side. `?level={info,success,warning,error}` (repeatable, case-insensitive) selects the levels shown; without `level` every level is shown, and unknown values are ignored (so `?level=none` shows no level). `?q=` filters by a case-insensitive substring of the service or message. The legacy `?filter=problems` (with no `level`) selects Warning and Error |
  | `/status/entries?after={seq}` | GET, HEAD | 200 JSON (below). A missing `after` means 0. An empty, negative, non-numeric, overflowing or repeated `after` gives `400 "invalid after: expected a non-negative integer sequence number\n"` |
  | `/status/{**rest}` | GET, HEAD | 404 not-found state |
  | `/status.js` | GET, HEAD | 200 `text/javascript; charset=utf-8` (embedded resource `Tiger.Web.status.js`, like `tiger.css`) |

- **Not ready:** before the hosted service has created the runtime
  (`TigerRuntimeHostedService.Runtime` is null), `/status` returns 503 with the
  `StateNotice` "Service log not available yet" state (no script), and
  `/status/entries` returns `503 "service log not available yet\n"`. The client
  treats the 503 like any failed poll (disconnected, retrying). Once the runtime
  exists, its log is shown even if services have stopped or failed.
- **ServiceLog:** still bounded to `MaxEntries` (500), now under a `Lock`. Each
  entry gets a `Sequence` (starting at 1, assigned under the lock) and the log has
  a random per-process `InstanceId`. `GetEntriesAfter(after)` returns a snapshot
  of the instance id, the oldest retained and latest assigned sequence (0 when
  empty) and the retained entries with a sequence greater than `after`. The
  existing `Log`/`Info`/`Success`/`Warning`/`Error`/`GetRecent`/`EntryAdded` API is unchanged for the console.
- **JSON shape** (System.Text.Json web defaults, default escaping):
  `{"logId","oldest","latest","capacity":500,"entries":[{"sequence","timestamp","time","level","service","message"}]}`.
  `timestamp` is UTC (`yyyy-MM-ddTHH:mm:ss.fffZ`), `time` is server local
  `HH:mm:ss`, and `level` is `info`, `success`, `warning` or `error`. The
  response is never filtered by severity; the page hides entries with CSS.
- **Gaps and restarts:** if `oldest > after + 1`, entries were evicted between
  polls; the script shows a notice with the dropped count and continues. If
  `logId` differs from the page's, the process restarted (sequences reset), so
  the script clears the list, shows a notice and resyncs from 0.
- **Page and script:**
  - The page states that history is in memory only (last 500 entries, cleared
    when the process exits). Each entry is a `<li>` with
    `<time datetime="{utc}">HH:mm:ss</time>`, level label, service and message,
    and a `level-{level}` class whose colours match the console (Info blue,
    Success green, Warning yellow, Error red).
  - The filter is a GET form: a "Levels" drop-down (`<details>`) with one
    checkbox per level, each showing its count of retained entries, plus "All
    levels" and "Warnings and errors" preset links; a search box (`q`); and an
    Apply button. The page always renders every retained entry. Unselected
    levels add `hide-{level}` classes to the log, which CSS hides, and entries
    that do not match `q` get the `hidden` attribute, so the form works without
    script. With script, the Apply button is hidden and changes apply in place,
    with no reload or refetch:
    - Checkbox and preset changes apply immediately; search input applies after
      a short debounce. The script toggles the classes and `hidden` attributes,
      updates the summary, counts and empty-state text, and syncs the URL with
      `history.replaceState` (no `level` when all are selected, `level=none`
      when none are).
    - While following, the view stays at the latest entry. While paused, the
      first entry at the top of the view that is still visible keeps its
      position.
    - New entries are always added, hidden by the same rules, so widening the
      filter shows the complete history.
    - A click outside the drop-down or Escape closes it.
  - Without script, the page is a complete server-rendered snapshot with a
    "reload" hint. The script polls every 5 seconds (`setTimeout`, `no-store`)
    from the page's latest sequence, renders with `textContent` only, keeps at
    most 500 entries in the DOM and ignores entries it already has.
  - Follow: at the bottom of the log region (4 px tolerance) new entries scroll
    into view. Scrolling away pauses follow, keeps the scroll position stable
    (including when old entries are trimmed) and shows "Paused" with a "Jump to
    latest" button that resumes follow. The log region sets
    `overflow-anchor: none` because the script compensates for trimmed rows
    itself; browser scroll anchoring would otherwise apply the correction twice.
  - A network error or non-2xx response shows the `StateNotice` "Disconnected -
    retrying" state; polling continues and the next success hides it and resumes
    from the last sequence.
  - Polling only reads the log; it never starts, stops or restarts services.
- **Shared components:** `StateKind` gains `NotReady` and `Disconnected`;
  `StateNotice` passes through extra attributes (`id`, `hidden`). `ShellLayout`
  takes an optional same-origin `Script` path (CSP stays `default-src 'self'`; no
  inline script or styles).
- **Test hooks:** `ServiceLog` has an internal `(TimeProvider, instanceId)`
  constructor, and the internal `TigerRuntime` constructor takes an optional
  `ServiceLog`, so tests get deterministic timestamps and log ids.

### CP06 implementation notes

- **Routes (CP06):** behind the CP04 request protections. Every page renders the
  `StateNotice` "Builds not available yet" state with 503 until the runtime exists.

  | Route | Methods | Result |
  |---|---|---|
  | `/builds?filter={expression}` | GET, HEAD | 200 build list (latest 50 by finish time, as in the console) filtered by the expression; ignored terms are listed. Empty cache and filtered-empty are distinct states |
  | `/builds?repo=&def=&id=&result=&kind=&branch=&pr=` (field form, no `filter`) | GET, HEAD | 302 to the canonical `/builds?filter=...` (empty fields and `all` are dropped). A value containing spaces, or a non-numeric `pr`, gives 400 "Filter not applied" |
  | `/builds/help` | GET, HEAD | 200 filter help (same rules as the console help) with a link back to `from` |
  | `/builds/{org}/{project}/{buildId}` | GET, HEAD | 200 build detail; 404 "Build not found" (may have been removed by retention) when the build is not cached in that org/project |
  | `/builds/{**rest}` | GET, HEAD | 404 not-found state |

- **Shared code:** `BuildFilter` (parsing, canonical `ToExpression`, SQL
  conditions, `filter.json` load/save) and `BuildQueries` (list, detail, PR,
  failed jobs/tests/Helix items, AzDO/PR URLs) moved out of `BuildBrowser`, which
  now uses them; console behavior is unchanged except that build detail now
  matches on project as well as org and build ID. The web components are
  `BuildTable` (shared list), `BuildDetail` (shared detail body for CP07/CP09),
  and the `BuildsPage`, `BuildsHelpPage` and `BuildDetailPage` route pages.
  Razor components are public, so the model records and `BuildFilter` are public.
- **Filter state:** the URL is the only web filter state. The web never reads or
  writes `filter.json`, so browser filtering does not change the console's saved
  filter. The filter box keeps the text as typed; links, `from` context and help
  use the canonical expression (ignored terms dropped).
- **List context:** detail links carry `?from=` (CP04 `NavigationContext`) with
  the list URL. The detail page recomputes that list from its `filter` to show
  "i of N" with Previous/Next links that keep the same `from`, so reload,
  deep links and back/forward all keep context. If the build is no longer in
  that list (for example newer builds pushed it past 50, or it no longer
  matches), the page says so instead of guessing neighbours. Without `from`
  there is no next/previous.
- **Ingestion vs. result:** result and ingestion status are separate columns and
  fields (Ingested, Queued, Ingesting, Retrying, Abandoned), with attempts, next
  retry and last error on the detail page. Failure details are only shown when
  ingestion is complete; otherwise a "Failure details not available" state
  explains why, so an incomplete build is never shown as having no failures.
  Canceled builds are complete without failure details and say so.
- **Prioritization:** GET (not HEAD) of the list or a detail page asks
  `BuildIngestionService.PrioritizeBuild` for each shown build whose ingestion
  is pending or failed (the only states a worker can claim). A singleton
  `BuildPrioritizer` remembers each build for 5 minutes (`TimeProvider`-based),
  so refreshes do not enqueue it again. The console keeps its existing behavior.
- **Presentation caps:** the list says when it shows the 50 most recent builds
  ("older builds are not shown"). Failed tests show the total count and say
  when only the first 50 are listed; Helix items say when only the first 15 are
  shown. Messages are truncated to their first line as in the console.
- **Unavailable sections:** Tests, Jobs, Helix and Analysis (BLD-4..7) are
  listed under "Diagnostics" as plain text marked "Not available yet", pointing
  to the console dashboard. They are not links.
- **Times** are shown as `yyyy-MM-dd HH:mm` in the server's local time zone
  inside `<time datetime="{utc}">`.
- **Tests:** `BuildPagesTests` (full rendered `<main>` for list, filtered,
  filtered-empty, empty cache, ignored terms, field-form redirect/400, help,
  detail with and without list context, next/previous, build outside the list,
  incomplete/retrying/canceled builds, expired build 404, not-ready 503 and
  prioritization cooldown) and `BuildFilterTests` (expression round-trip and
  `filter.json` compatibility). Browser-checked against a copy of a real
  database: filter round-trip, field-form redirect, detail Next/Previous,
  reload, history back and "Back to builds", a retrying build and a 404.
- **Limitations:** pages do not refresh live (reload to see new builds or
  ingestion progress); a rejected field form does not echo the submitted values;
  PR links assume GitHub, as in the console.

### CP07 implementation notes

- **User-confirmed semantics (before implementation):** aggregate global Tests
  by exact test name across all sources, not a representative org/project.
  Count distinct `(organization, build_id)` pairs, including colliding numeric
  IDs from different organizations. Build links open the selected occurrence by
  default; global Tests opens the latest failure. The selected occurrence has an
  explicit link to latest, and latest retains a link to the originating
  occurrence as well as the originating build/list context.
- **Routes:** all behind the existing request protections; GET and HEAD:

  | Route | Meaning |
  |---|---|
  | `/tests?filter={expression}` | Top 50 distinct failing names, ranked by matching failing-build count then name; source count is explicitly aggregate |
  | `/tests/help?from={listUrl}` | Matching rules, exclusions, defaults and window semantics |
  | `/tests/failure?name={exactTitle}` | Latest cached failure across all sources, ordered by build finish time, then source/build/run/result for deterministic ties |
  | `/tests/failure/{org}/{project}/{runId}/{resultId}?name={exactTitle}` | Exact occurrence; all source/run/result/title fields must match a cached failure |

  Titles are query parameters so slashes, spaces, generic type syntax and other
  punctuation round-trip without changing route segments. An expired or missing
  occurrence returns 404, never an implicit latest-failure fallback. Missing
  runtime returns 503; unknown Tests subpaths return 404. Unsafe `from`/`origin`
  context is ignored using the existing local-path validation.
- **Shared owners:** `FailureDetail` owns diagnostics, mode labels, source/run/
  result identity, full error/stack, Helix metadata/console link/deadletter
  banner and related builds. `FailurePage` supplies resolved
  data/context, not alternate markup. Build failures are grouped by run ID/name
  and link to exact results. Related builds use CP06 `BuildTable` with an
  optional source column; every build link still enters `BuildDetailPage`/
  `BuildDetail`. CP06 `BuildsWeb.WithContext` now also supports URLs that already
  carry query parameters.
- **Filters:** extracted `TestFilter` and `TestQueries` are shared with the
  console Test browser; test filtering reuses `BuildFilter` conditions and
  `BrowserUI.ApplyMultiPattern`. Builds and Tests share `FilterEditor`; the
  test editor is expression-based with help and clear. Matching retains
  inclusion OR/exclusion AND NOT, substring/wildcard/exact rules and default
  Helix pseudo-test exclusion. Web filters never read/write console filter
  files. Unrecognized terms are listed. Saved console filter fields remain
  compatible; invalid saved test-filter JSON now surfaces an error instead of
  silently discarding the user's filter.
- **Scope and limits:** list counts apply to the current filter. Detail counts,
  branches, latest failure and history intentionally cover all cached failures
  for that exact name, independent of list filters; pages say so explicitly.
  History is the latest 30 distinct builds, with source, result, pipeline, PR,
  finish time and ingestion state. The existing build failure list cap of 50
  results remains explicit, including when a run is only partially listed.
  Global console Tests now shares the aggregate identity/count/history behavior
  rather than choosing an arbitrary source. Console build drill-down retains
  its source-scoped latest-failure behavior.
- **Navigation:** `from` preserves list/build/filter context; `origin` preserves
  the selected occurrence when viewing latest. Error and stack text wrap by
  default, with no page toggle. Existing `wrap=off` links still work and
  survive related-build round-trips. The existing 2048-character local
  return-path limit still applies; repeated deeply nested navigation can fall
  back to default context. Identity and diagnostics never depend on that
  optional navigation context.
- **Verification:** `dotnet test --nologo` (with binlog) passed all 446 tests.
  New full-value page/query tests cover aggregate counts across organization
  collisions and projects, duplicate results within a build, exact occurrence
  versus latest, encoded names, PR target branches, inclusion/exclusion and
  source filters, Helix defaults/deadletter/missing stack, wrapping, history
  round-trips, expired identity/unsafe context, startup-not-ready and
  empty/filtered-empty states and
  the actual 50-name/30-build caps. Existing build/shell rendering expectations
  were updated.
  Browser-checked with `tiger serve --port 5277` against a synthetic, isolated
  `TIGER_HOME` (three source identities, colliding org build/run IDs and repeated
  failures). Navigated global filtered Tests -> latest -> older source's build
  -> exact occurrence -> latest; checked differing source/run/error labels,
  originating-occurrence link, wrap toggle/reload, related-build return, Helix
  inclusion/exclusion and clear restoring defaults. The real database was not
  accessed or modified. The preview process was stopped afterward.
- **Limitations / next owners:** no live refresh or paging beyond stated caps.
  Cached Helix files/shared work-item navigation remain explicitly unavailable
  for CP08, and task creation remains explicitly unavailable for CP12. No task
  submission, CP08 implementation or schema changes are included.

### CP08 implementation notes

- **User-confirmed defaults:** job issues start errors-only with wrapping enabled
  and the first ten matching issues per job. "Show all issues per job" expands
  the cached messages without truncating their text. The build Helix section
  starts with fifteen distinct work items and offers "Show all work items".
  Both limits show exact totals and remaining counts, including zero.
- **Routes:** all behind the existing request protections; GET and HEAD:

  | Route | Meaning |
  |---|---|
  | `/builds/{org}/{project}/{buildId}/jobs` | Cached timeline issues grouped by job, with task identity and task-log links. Job records use their own name; tasks use their parent name or their own name when missing |
  | `/helix/work-item?job={job}&item={workItem}` | Shared cached Helix diagnostics, console and file links, with build/failure origin preserved in `from` |

  Jobs return 404 for an unknown/expired build or wrong project, 503 before
  runtime startup, and an explicit not-ready state for incomplete/canceled
  ingestion. Empty cache and severity-filtered-empty are distinct. Helix returns
  503 before startup and 404 when work-item metadata is not cached, while still
  showing the supplied identity, standard console endpoint when possible and
  explicit missing-data messages. Identity uses encoded query values; context
  is optional, validated with the existing local-return-path rules.
- **Shared owners:** `BuildQueries.GetTimelineIssues` now supplies the console
  and web job viewers. `HelixQueries.Load` owns cached detail/file parsing for
  console failure loading and the web work-item route. `HelixDetail` owns
  deadletter, state, exit-code and file presentation in both `FailureDetail`
  and the dedicated work-item page. Build work-item links enter that same page,
  never a second implementation. `HelixConsoleLink` owns cached-console versus
  standard-endpoint selection in the build section and shared detail. The
  console's separate build Helix query now reuses `BuildQueries` as well.
- **Controls/navigation:** `severity=all`, `wrap=off` and `issues=all` are URL
  state on Jobs; toggling any control preserves the others and `from`.
  Unwrapped full messages scroll horizontally instead of being shortened.
  `helix=all` expands build work items and is retained when returning from
  work-item detail. Failure wrapping, exact occurrence and originating build/
  list remain intact on work-item round-trips. These read-only pages do not
  automatically refresh or fetch live Helix data.
- **Missing/invalid data:** zero, nonzero and unknown exit codes are distinct;
  deadletters explicitly identify infrastructure failures. Missing file lists,
  invalid cached file JSON and missing/unsafe file URLs are visible, never
  implicit success or silently omitted links. Only absolute HTTP(S) console,
  file and task-log links are rendered; invalid cached console URLs produce
  explicit feedback and link to the standard Helix endpoint instead. External
  links open with `noopener noreferrer`. Missing work-item identity does not
  fabricate a console link.
- **Verification:** `dotnet test --nologo` (with binlog) passed all 461 tests.
  New full-value rendering/query/navigation tests cover both Helix entry
  paths, shared diagnostics, deadletters, cached and standard console links,
  unsafe links, missing/invalid files and metadata, nullable identity and
  exit codes, encoded names, source isolation, duplicate work-item association,
  actual 10/15 thresholds and expansion, severity/wrap state, startup, HEAD
  and incomplete/expired-build states. Existing build/failure snapshots were
  updated; console tests still pass.
  Browser-checked `tiger serve --port 5278` using synthetic data in an isolated
  `TIGER_HOME`: build -> Helix and exact failure -> Helix produced identical
  diagnostic markup and preserved each origin; deadletter, file/console
  destinations and invalid-link text were inspected. Checked severity change,
  wrapping/horizontal scroll without document overflow, 10-of-12 -> all
  messages, 15-of-16 -> all work items and retained expansion in return links.
  Browser requests also verified missing file lists, malformed file metadata,
  zero/unknown exit codes and absent work-item metadata. The real database was
  not accessed or modified, and the preview process was stopped afterward.
- **Limitations / next owners:** expansion renders all matching cached results,
  not independent paging; there is no live timeline or general Helix browser.
  External console/file downloads were not exercised (synthetic URLs).
  Analysis remains unavailable for CP09, task creation for CP12. No schema or
  CLI subcommand changes, task submission or CP09 implementation are included.

### CP09 implementation notes

- **User-confirmed defaults:** diagnoses and transcripts render as Markdown via
  Markdig. The transcript page shows the first 10,000 characters with an exact
  size notice and a full download. The build page embeds an analysis summary
  (status, category, times, preview or error) linking to the full view.
  Re-run and Force full analysis both require a confirmation page. Duplicate
  requests stay submittable but never queue again: while a build's analysis is
  queued or running, the POST reuses the existing work and the detail page
  says nothing new was queued.
- **Routes:** behind the existing request protections; GET and HEAD unless noted:

  | Route | Meaning |
  |---|---|
  | `/analysis` | Latest 50 analyses with status, pipeline/build, category, start time and preview; detail links carry list context |
  | `/analysis/{org}/{project}/{buildId}` | Shared analysis detail; `result=queued` or `result=in-progress` shows the outcome of a queue request |
  | `/analysis/{org}/{project}/{buildId}/log` | Transcript viewer (capped); `download=1` returns the whole file as a Markdown attachment |
  | `/analysis/{org}/{project}/{buildId}/queue?mode=normal\|full` | Confirmation page explaining the mode; invalid mode 400, service unavailable 503 |
  | `POST /analysis/{org}/{project}/{buildId}/queue` | Antiforgery-protected; accepts the work and redirects (POST-redirect-GET) to the detail page |

  All return 503 before runtime startup and 404 for unknown builds or wrong
  projects. Context (`from`) is preserved through detail, transcript, confirm
  and the post-queue redirect, so entry from a build shows "Back to build".
- **Shared owners:** `AnalysisQueries` (new) owns diagnosis recovery, known-issue
  parsing, previews and transcript reading for both the console
  `AnalysisBrowser` and the web; the console now calls it instead of private
  copies. `AnalysisDetail` is the one detail component, used standalone and as
  the build-page embed. `MarkdownView` is the shared Markdown renderer for later
  health/agent consumers; `TimeText` renders local times. `AnalysisOperations`
  is the RUN-6 registry for analysis. `BuildAnalysisService` gained
  `GetWorkState` and `TryRequestAnalysis`, which atomically refuses to queue a
  build already queued or running (used by the web; the console keeps its
  existing `RequestAnalysis` call).
- **Controls/navigation:** Re-run (normal) and Force full (skip the known-issue
  check) are distinct links to distinct confirmation pages and distinct `mode`
  values; Cancel queues nothing and returns to the analysis detail. Accepted
  work runs on the runtime's analysis worker, so reload, navigation or
  disconnect never cancels or repeats it. Progress (Queued, Running, Complete,
  Known issue, Failed, Interrupted) is shown with the requested mode and
  refreshes on reload; there is no automatic refresh. When the analysis
  service is not running, actions are replaced by that explanation, and pages
  return 503 before runtime startup.
- **Missing/invalid data:** not analyzed, failed (with escaped error text),
  interrupted (stored pending/running with no active work) and finished-without-
  result are distinct. Known-issue analyses list new-format, old-format (linked
  when the issue is cached) and plain lines. Legacy 503-character truncated
  diagnoses are recovered from the transcript's `## Transcript` section only
  when it extends the stored prefix. Transcripts are served only from
  `analysis-logs` under the data directory; no log, a missing file, a path
  outside that directory and read errors each get explicit not-found text, and
  no server-local file path link is rendered. Markdown disables raw HTML;
  only HTTP(S), local and fragment links survive (external ones open with
  `noopener noreferrer`), other links, mailto autolinks and external images
  keep only their text.
- **Verification:** `dotnet test --nologo` passed all 487 tests. New
  full-value tests (`AnalysisPagesTests`) cover the list and empty list, detail
  from the list and from a build (identical shared markup with differing
  context), build-page embeds, known-issue formats, legacy recovery, failed/
  interrupted/not-analyzed/unknown states, small/large/missing/outside/absent
  transcripts and the download, confirm pages for both modes, invalid mode,
  service stopped between confirm and POST (nothing queued), and a POST plus a
  duplicate POST while a controlled fake analyzer is running (one analyzer call
  with force-full semantics, `in-progress` notice, Running then Complete).
  Build page snapshots were updated. Browser-checked `tiger serve --port 5279`
  with synthetic data in an isolated `TIGER_HOME`: entered through Builds
  (embed -> Open full analysis -> Back to build) and Analysis, checked sanitized
  Markdown and tables, known-issue links, full legacy recovery, the capped
  transcript notice, confirm pages and no horizontal overflow. No queue POST
  was sent from the browser, so no real analysis or agent ran; the real
  database was not accessed, and the preview process was stopped afterward.
- **Limitations / next owners:** the operation registry is in memory (500
  entries) and lost on restart; stored results still show afterward. A re-run
  deletes the previous result when queued, so the list omits that build until
  the worker starts it (the detail page shows Queued). Legacy recovery reads
  any stored log path, matching the console. A real LLM/Copilot analysis run
  was not exercised. Create agent task remains for CP12. No schema or CLI
  subcommand changes.

### CP10 implementation notes

- **User-confirmed decisions:** manual re-runs join any active evaluation for the
  same report, including scheduled work; they do not queue an extra evaluation.
  Public gist confirmation publishes the exact previewed snapshot, even if a
  newer current report arrives before submission. A confirmation is single-use:
  retries/replays show its existing operation, including failures, rather than
  publishing again.
- **Routes:** all are behind the existing Host/Origin/antiforgery protections.
  Reads support GET and HEAD; only protected POSTs start external work.

  | Route | Meaning |
  |---|---|
  | `/health` | Filesystem-backed report index, including the no-reports-yet state |
  | `/health/{repositoryFolder}/{pipelineFolder}` | Current state, re-run form, publication link and operation feedback |
  | `/health/{repositoryFolder}/{pipelineFolder}/runs` | Saved historical logs, newest first |
  | `/health/{repositoryFolder}/{pipelineFolder}/runs/{timestamp}` | Stable historical report identity; retained-away files return an explicit 404 |
  | `/health/{repositoryFolder}/{pipelineFolder}/gist` | Explicit public-publication warning, exact snapshot preview, Confirm and Cancel |
  | `POST .../rerun` | Accept/join runtime-owned evaluation, then redirect to current report with `operation=` |
  | `POST .../gist` | Consume a valid preview, accept publication, then redirect to its operation result |

  `view=source` / `view=rendered` selects presentation; `download=1` reads the
  complete Markdown as plain text with `text/markdown`. Gist viewer links retain
  `operation=` so toggling and reading the complete snapshot never reload the
  current state or silently substitute newer content. Expired/invalid publication
  previews return 409 and require a new review. Unknown reports and missing
  current/historical files return 404; pre-startup pages return 503.
- **Shared owners:** health's `DocumentView` wraps CP09's safe `MarkdownView`
  renderer with source/rendered controls and a 10,000-character display cap.
  Current state, historical runs and publication previews use that same viewer.
  The source pane wraps long lines. Full report links read all content.
  `HealthReports` owns discovery and controlled file access; only enumerated
  repository/pipeline folders and strict timestamp filenames are served. Linked
  directories/files are not followed. Original cached repository/pipeline names
  are recovered by matching their existing filesystem encoding. If that mapping
  is absent or ambiguous, the saved report remains readable but re-evaluation is
  explicitly unavailable rather than targeting a guessed name.
- **RUN-6 and evaluation coordination:** `HealthOperations` is process-owned.
  Accepted work runs independently of the request. `HealthAgentService` now
  atomically shares one active task per encoded report folder across scheduled,
  console-service manual and web requests on that service instance. Web requests
  use the runtime's existing health service. Scheduled checks still honor the
  no-new-build rule; manual checks bypass it. Ingestion-not-ready, evaluator
  failure, missing evaluator output and shutdown are reported as failures, not
  successful evaluations. The previous report stays on disk while evaluation
  runs. Shutdown cancels and awaits accepted evaluations before database disposal.
  Same-second saved logs receive distinct timestamp filenames instead of
  overwriting a previous run.
- **Public publication:** production invokes `gh gist create --public
  --filename health.md -`, writing the confirmed Markdown to stdin (no report
  temp file or shell-interpolated arguments). The preview includes the report
  heading and exact content to be sent. A second confirmation for the same
  preview never retries, even after failure. If a separate preview is confirmed
  while publication for that report is active, it is marked Reused/not published
  with a link to the existing publication; its different snapshot is never
  silently substituted. Successful results show a clickable full HTTPS gist URL.
  Permission/process failures and invalid returned URLs are explicit and logged.
  Shutdown cancels/awaits publication; ambiguous outcomes advise checking GitHub
  before retrying. Cancel is navigation only and performs no publication.
- **Limits/lifetime:** operation results and previews are in memory, capped at
  500 entries and 5,000,000 snapshot characters. Old inactive entries are evicted,
  never active work. Publication previews refuse reports exceeding 1,000,000
  characters rather than publishing a truncated report. Tracking is lost on
  restart; the UI explains that a missing operation is not evidence that
  publication did not happen. Evaluations use the existing readiness windows,
  15-minute schedule and ten-log retention policy. Reports refresh manually;
  navigating back to a current report also shows its latest tracked evaluation.
- **Verification:** `dotnet test --nologo` passed all 499 tests. New full-value
  health tests cover index/current/history/source/rendered views, full reads,
  sanitized Markdown, display caps, empty/missing/retained-away states,
  ingestion/evaluator failures with state retention, both manual/scheduled
  joining directions, navigation-independent work, duplicate requests, shutdown,
  stopped-service rechecks, exact publication snapshots, cancellation, replay
  protection, concurrent previews, expired tokens, publication caps, controlled
  permission failures and invalid URLs. The generic unfinished-area shell test
  now uses Configuration because Health is implemented.
  Browser-checked a controlled in-process host on port 5280 with an isolated
  `TIGER_HOME`: current and historical navigation, rendered/source toggles, an
  actually removed historical file, safe Markdown, no horizontal overflow,
  re-run then navigation away/back, gist Cancel and confirmed publication
  returning a synthetic URL after navigation. Evaluator and publisher were
  replaced with controlled responses; no real public gist or external health
  evaluation was run, and the real database was not accessed. Preview processes
  were stopped. Screenshot capture timed out; browser DOM/text and interaction
  checks completed.
- **Exclusions:** no schema changes, CLI subcommand changes, real external
  publication or CP11 implementation. The existing standalone console health
  command's separate service instance is unchanged; coordination here covers
  the runtime-owned service used by `serve`.

### CP11 implementation notes

- **User-confirmed log behavior:** every request reads a fresh live snapshot.
  Refresh, rendered/source switches and full-log reads may therefore show newer
  content. Logs do not stream and snapshots are not retained by the web host.
- **Routes:** `/agents` lists the latest 30 tasks returned by `gh agent-task
  list`; `/agents/{sessionId}` reads task detail; `/agents/{sessionId}/logs`
  fetches a live log snapshot. All support GET and HEAD, use the existing request
  protections and return `Cache-Control: no-store`. `view=source` selects the
  source view; `download=1` on logs returns complete plain-text output.
  Unknown routes/invalid session identities return 404 without invoking `gh`.
  A JSON `null` detail is 404; command/authentication failures and malformed
  responses return an explicit 502, not an empty list. Startup is 503.
- **Shared owners:** logs reuse CP10's `DocumentView` and CP09's safe
  `MarkdownView`, including source/rendered controls, HTML/link sanitization and
  the 10,000-character display cap. `DocumentView` now accepts a full-content
  label so logs do not refer to a nonexistent "full report" link. Existing health
  wording is unchanged. Notices reuse `StateNotice`, and timestamps use
  `TimeText`. The console's task JSON model was moved to shared `AgentTaskInfo`;
  console behavior is unchanged.
- **Live versus local:** list/detail state, repository, session, timestamps and
  PR metadata come from GitHub. The "Submitted from Tiger" indicator is based
  only on matching SQLite `agent_tasks` session IDs; "Not tracked by Tiger" does
  not claim that a task was created elsewhere. Older tracked tasks absent from
  GitHub's 30-task result window are not merged into the live list. Unknown future
  task states are displayed rather than guessed or hidden.
- **Browser behavior:** refresh is manual, with a loading notice and `aria-busy`
  while following same-tab agent links. Browser history restores clear that
  notice; same-document fragment links and new-tab PR links do not activate it.
  Initial requests also use the browser's normal document-loading indication.
  `agents.js` provides only this navigation feedback; it does not poll or fetch
  data. Without JavaScript the links still work. Safe PR URLs are direct
  `target="_blank"` hyperlinks with `noopener noreferrer`. The server never
  invokes `gh pr view --web` or any browser-launch operation.
- **Process boundary:** web reads use asynchronous `gh` processes with argument
  lists, no shell interpolation or prompts, concurrent stdout/stderr draining
  and a 30-second timeout per command. Request cancellation/timeout stops the
  local fetch process, not the GitHub task. Missing executables, unsupported
  commands, authentication errors, invalid JSON/identities and unavailable logs
  are explicit and failures are recorded in the service log. Error detail is
  HTML-encoded and limited to 4,000 characters. Logs need a returned repository;
  Tiger does not guess one.
- **Verification:** `dotnet test --nologo` passed all 515 tests. New full-value
  tests cover task states and refresh, current local tracking, detail/PR links,
  unsafe links, rendered/source/full logs, HTML sanitization, the exact display
  cap, empty lists/logs, missing tasks, missing/unsupported tools, authentication
  failures, malformed responses, invalid identities, unavailable repository
  metadata, command arguments, pending reads and HEAD requests. Generic shell
  placeholder tests now target Configuration rather than Agents.
  Browser-checked port 5281 using isolated `TIGER_HOME` and a temporary host with
  background workers disabled. A controlled fake `gh` executable exercised
  completed/in-progress/cancelled/waiting/queued/failed states, local tracking,
  detail refresh, rendered/source logs, safe HTML/links, empty and error states,
  and fresh full-log reads. Checked loading visibility/`aria-busy` on refresh,
  reset after navigation, fragment links, direct external PR anchor behavior and
  no horizontal overflow. No real task was created and the real database was
  not accessed. Preview processes were stopped.
- **Limitations/exclusions:** production GitHub account permissions and live
  task availability were not integration-tested; external behavior was
  controlled. Large logs are fetched into memory before display truncation.
  No task creation, cancellation or editing, schema changes, CLI subcommand
  changes or CP12 implementation are included.

### CP12 implementation notes

- **User-confirmed decisions:** separate reviews of the same context reuse an
  active submission rather than creating another task. Each confirmation is
  single-use, including failures and ambiguous outcomes; retry requires a new
  review and an explicit warning to check GitHub first.
- **Shared owners:** `AgentTaskComposer` owns both test-failure and analysis
  instruction entry, exact final-prompt review, confirmation/cancellation and
  operation feedback. `FailureDetail` links the resolved occurrence (even when
  entered through global latest-failure mode); standalone `AnalysisDetail`
  links the selected build's saved diagnosis/known-issue context. Both preserve
  their return path. Context uses the existing console builders
  `BrowserUI.BuildTestAgentContext`, `AnalysisBrowser.BuildAgentContext` and
  `AgentTaskPage.BuildPrompt`, including legacy diagnosis recovery. Instructions
  are required for tests (also validated server-side), optional for analysis.
  The web does not introduce a second prompt format or require a local editor.
- **Routes:** all behind the existing Host/Origin/antiforgery protections;
  responses are `no-store`. Reads support GET and HEAD.

  | Route | Meaning |
  |---|---|
  | `/agents/compose/test/{org}/{project}/{runId}/{resultId}?name={exactName}&from={context}` | Resolve the exact cached failure and show contextual instructions |
  | `/agents/compose/analysis/{org}/{project}/{buildId}?from={context}` | Resolve the build's saved analysis and show optional instructions |
  | `POST` to either compose route | Revalidate source/repository/instructions, save the complete final prompt, then redirect to its review |
  | `/agents/submissions/{reviewId}` | Show the exact saved prompt and review state; refresh performs no mutation. A succeeded submission redirects to `/agents/{sessionId}` |
  | `POST .../{reviewId}/submit` | Atomically consume the review and wait for `gh agent-task create` plus tracking; success redirects to `/agents/{sessionId}`, failure re-renders the review inline (502) without a confirm button, and non-reviewable states return 409 |
  | `POST .../{reviewId}/cancel` | Invalidate an unsubmitted review; no GitHub command |

  Initial form Cancel is navigation only. Review Cancel consumes that review,
  so replay cannot later submit it. Missing runtime returns 503; missing source
  returns 404; unresolved/non-GitHub repository and missing/expired reviews
  return explicit 409 states. Analysis actions require saved context; the build
  summary continues linking to the full shared analysis view.
- **RUN-6:** `AgentSubmissions` owns immutable review snapshots, lifecycle
  timestamps and submission work. Admission is atomic under a lock; the submit
  request then blocks until GitHub returns (bounded by the 30-second `gh`
  timeout). A replay
  returns its existing result, including after failure/cancellation; a separate
  review for an already-running target is consumed as Reused with a link to the
  original submission, never silently submitting its different prompt.
  Submission uses CP11's bounded asynchronous `gh` process runner with argument
  lists: `gh agent-task create -F {savedFile} -R {reviewedRepository}`. The saved
  file is checked against the reviewed snapshot before invoking `gh`. Source
  changes after review do not replace the reviewed prompt. The work runs on the
  host shutdown token, so request cancellation and disconnect do not cancel an
  in-flight create; host shutdown cancels
  and awaits submissions before runtime/database disposal.
- **Results/errors:** the returned GUID session is linked to CP11 task detail
  and stored through existing `InsertAgentTask`, retaining the repository,
  agent name and saved prompt path. Process/authentication errors, timeouts,
  malformed success output, changed/missing prompt files and tracking failures
  are explicit and logged. Tracking failure retains the returned session link
  and warns not to resubmit. An unknown external outcome never looks like a
  successful task or an invitation to blindly retry.
- **Limits/lifetime:** at most 500 process-local reviews/results and 5,000,000
  prompt characters; active submissions are not evicted. Prompts over 1,000,000
  characters are refused, not truncated. Expired/restarted review IDs cannot
  submit and warn that missing tracking does not prove no task was created.
  Reviewed prompt files remain under the data directory's `agent-tasks`, as
  with console tasks; in-memory registry eviction does not delete these files.
  Progress refresh is manual, not polling.
- **Verification:** `dotnet test --nologo` passed all 534 tests. New full-value
  tests cover complete test/analysis prompts, optional/multiline and required
  instructions, shared form/review/result HTML, selected source identity,
  source changes after review, valid-token replays during/after submission,
  concurrent reviews, cancellation, navigation-independent work, exact command
  arguments and SQLite tracking, controlled authentication/malformed-output
  failures, prompt tampering, tracking failure with returned session retention,
  host shutdown, missing/expired contexts, invalid repositories, unsafe return
  paths, HEAD and baseline request protection. Existing failure/analysis page
  snapshots now include task links.
  Browser-checked port 5282 with synthetic data under an isolated `TIGER_HOME`,
  workers disabled and controlled `gh` command responses. Entered from Tests
  and build-origin Analysis, verified required versus optional instructions,
  complete prompt review and preserved origin, canceled a test review (zero
  create calls), submitted analysis once, navigated away while Running, then
  returned to Succeeded and followed the session link to "Submitted from Tiger".
  A controlled authentication failure remained Failed after refresh and a
  valid-token replay; exactly two create calls occurred across one success and
  one intentional failure. Checked HTML encoding and no horizontal overflow.
  No real external task was created and the real database was not accessed or
  modified. The controlled preview process was stopped afterward.
- **Exclusions/limitations:** real GitHub permissions and external task creation
  were intentionally not integration-tested. In-memory review/operation state
  does not survive process restart; accepted GitHub tasks and saved local
  tracking do. No schema/CLI subcommand changes, external task cancellation,
  configuration changes or CP13 work.

### CP13 implementation notes

- **Decisions (user-approved defaults):** stale edits are detected with a
  whole-config revision token (first 16 hex characters of the SHA-256 of the
  serialized config) carried by every form and removal link; a mismatch returns
  409 with the current configuration and keeps typed input. Saves are refused
  (409) when config.json on disk no longer matches the server's in-memory
  config (for example edited by hand or by the console dashboard) or cannot be
  read, so external edits are never overwritten; the user restarts `tiger serve`
  to load them. Every removal (repository or source) needs a confirmation page;
  removing a source's last repository warns that it will monitor all
  repositories. Every successful change requests a full-window backfill
  immediately. Validation is strict: values are trimmed; empty, overlong (256),
  control characters, `/` or `\` in organization/project are rejected; GitHub
  repositories must be `owner/name`; TfsGit takes a name or ID; duplicates are
  case-insensitive; types are GitHub or TfsGit.
- **Shared component:** `ConfigEditing` holds the copy-on-write edit rules
  (add/delete source, add/remove repository, set type, outcomes) used by both
  `ConfigEditor` (console behavior unchanged) and the web
  `ConfigurationOperations`, which serializes edits with a lock, validates,
  checks revision and disk state, saves config.json, publishes the new source
  list to the running services (they read `config.Sources` on their next pass)
  and calls `BuildBackfillService` to request backfill.
- **Web:** `/config` (CFG-1) shows config path, poll interval and ingestion
  window (read-only for parity), and each source with type, repositories or
  explicit all-repositories text, plus add-repository/set-type/add-source forms.
  `/config/delete-source` and `/config/remove-repository` are confirmation pages
  (Cancel changes nothing); protected POSTs (antiforgery + same-origin) apply the
  change and redirect (PRG) to `/config?change=id`, whose process-local notice
  (bounded to 32) reports what was saved or "Nothing was changed" (no save or
  backfill). Invalid input re-renders with 400 and retained drafts; conflicts
  return 409; unknown confirmation targets 404; other `/config/...` paths are
  Not Found. The unavailable-area placeholder is removed since every area now
  exists.
- **Verification:** `ConfigurationPagesTests` covers display, all-repositories
  semantics, add/remove/type/delete flows with persisted config.json and runtime
  backfill request counts, duplicate/missing/stale/bad-type/external-edit/
  unreadable-file conflicts, invalid input with retained drafts, confirmations
  and cancellation, unchanged-type no-op, and copy-on-write isolation; existing
  return-path tests moved to Build filter help. Browser-checked port 5282 with
  an isolated `TIGER_HOME`: added a repository, followed a stale removal link
  (409, nothing removed), confirmed a removal, set the type to TfsGit and
  rejected an invalid organization; each persisted change was verified in the
  test config.json. The user's real config and database were not touched.
- **Exclusions/limitations:** poll interval and ingestion window are not
  editable. Concurrent console and web edits are not merged; the web refuses to
  save after external edits until restart. Cached builds from removed sources or
  repositories are kept until retention. No schema/CLI subcommand changes.

### Navigation and view-context contract

- Each experience has **one canonical, bookmarkable identity route** (for example
  `/builds/{org}/{project}/{buildId}`). Origin and list context travel as
  **query parameters** (for example `?from=build:{org}/{project}/{id}&filter=...`),
  so normal back/forward, reload and deep links work.
- The route's page component resolves identity and data, parses context into a
  small typed context record, derives breadcrumbs from it, and
  passes data plus context as explicit parameters to the **shared component**
  that owns the experience (see [Shared component ownership](#shared-component-ownership)).
  Shared components never branch on route names or the caller's identity.
- Missing or invalid context falls back to default breadcrumbs; it is not an
  error. A missing identity is an explicit not-found/expired state.
- Action visibility comes from context, but every mutating endpoint re-checks
  capability server-side.
- Exact route shapes and identities, including the test-identity semantic trap,
  are decided by the owning checkpoint (CP06, CP07, and so on) within this
  contract.

### Live updates and request-independent operations

- **Only the Status page (OPS-1, CP05) updates automatically.** It is the only
  console screen that refreshes itself today (`ServiceLog.EntryAdded`,
  `DashboardCommand.cs:214`).
  - It polls every 5 seconds with a small script:
    `GET /status/entries?after={seq}` returns only new entries, each with a
    sequence number, from the bounded 500-entry in-memory history.
  - Only the log region updates, so follow/pause, scroll position and the
    severity filter are preserved.
  - A failed poll shows a "disconnected / retrying" state. The next successful
    poll resumes from the last sequence number.
- **Every other page refreshes manually** (browser reload or an explicit Refresh
  link). This matches the console, where those screens change only on a
  keypress or manual refresh. There is no full-page timed reload anywhere,
  because a reload would reset scroll position, selection and forms.
- RUN-6 design (implemented minimally by CP09, CP10 and CP12): long work is
  tracked in a process-owned, in-memory operation registry (kind, target, state
  accepted/running/succeeded/failed, message, timestamps). Long work includes
  analysis, health re-evaluation, gist publication and task submission.
  - A mutating POST registers the operation and redirects to a GET page that
    shows its state (POST-redirect-GET). Refreshing that page re-reads the
    state and never resubmits the request.
  - Work runs on the runtime, not the request, so refresh, disconnect or tab
    close never cancels or repeats it.
  - A request for the same kind and target while one is active returns the
    existing operation instead of starting a duplicate.
  - Progress becomes visible when the user refreshes.
  - The registry is not persisted across restarts.
- Each implementing checkpoint uses only the registry features it needs; CP01
  does not mandate building the full registry up front.
- **Deferred refinement:** server push (SignalR) may be considered later for
  Status or operation progress. It is not part of this migration.

### Browser request protections

Baseline implemented in CP04 and reused by every later checkpoint:
- Loopback-only binding (above). It is a network boundary, not authorization.
- **Host header allowlist** (`127.0.0.1:{port}`, `localhost:{port}`); anything
  else gets 400. This blocks DNS rebinding.
- All mutations are **HTTP POSTs** protected by ASP.NET Core **antiforgery
  tokens** plus an **Origin / `Sec-Fetch-Site` same-origin check**. GET never
  mutates.
- **No CORS.**
- Response headers: CSP `default-src 'self'`, `frame-ancestors 'none'`,
  `X-Content-Type-Options: nosniff`.
- Safe rendering: Razor auto-encoding. Markdown is rendered with raw HTML
  disabled (library chosen by its first consumer). Reports, logs and transcripts
  are served only through controlled ID-based endpoints, never by raw filesystem
  paths. Credentials stay server-side.

### Minimal web test approach

- Tests stay in `Tiger.Tests` (xUnit). Add only
  `Microsoft.AspNetCore.TestHost` when CP03 first needs it.
- The `serve` pipeline is built by one shared method, so tests host the same
  pipeline in memory with `UseTestServer` and a controlled runtime or fixture DB.
- Endpoint tests assert the **complete** status, relevant headers and body with
  `Assert.Equal` raw strings. Cover readiness, Host/Origin rejection, antiforgery
  failure, the Status polling endpoint and explicit unavailable/not-found states.
- Shared components are rendered with ASP.NET Core's built-in `HtmlRenderer` and
  compared as complete HTML, including the same component under two entry
  contexts to prove reuse.
- Browser smoke checks (CP04) and acceptance journeys (CP14) are exercised
  manually by the coordinator. No Playwright or browser-automation dependency
  for now.

## CP14 parity evidence

**Accepted with the explicitly approved controlled-integration limitation below.**
CP00-CP13 were already Accepted before this audit. No deferred features, schema
changes or CLI subcommand changes were added.

### Scope, decision and reproducible evidence

All verification used isolated synthetic `TIGER_HOME` directories. The user's
normal config/database were not opened, changed or deleted. Controlled Kestrel
fixtures exercised the real host, pages, forms and operation workers; a separate
fixture ran all seven real services with controlled AzDO HTTP, `gh`, analyzer and
health-evaluator responses. The production executable was separately exercised
for headless startup, startup errors, console navigation and Ctrl+C shutdown.
Scratch fixtures/evidence remain session artifacts, not application code or a
new test/tool dependency. All preview processes were stopped; ports 5294-5296
were released.

**User-approved exception:** the user answered **true** to "Allow simulated
external services for the final checks" after this explanation:

> The final checks can safely simulate GitHub and AI replies while testing Tiger's
> actual browser controls and background workers. That proves Tiger's behavior,
> but not whether your real accounts can run AI analyses or create GitHub tasks.
> Is that enough to finish CP14, with this limitation recorded? I will not create
> real GitHub tasks or public gists.

This approves controlled responses, not a claim that live integrations passed.
Real AzDO ingestion/access, GitHub credentials/permissions and task/gist creation,
and real model execution/output remain **unverified**. No real GitHub task or
public gist was created. No other local gate was waived.

**Required regression command:** `dotnet test --nologo -bl:{{}}` (PowerShell
binlog spelling): **560 passed, 0 failed, 0 skipped**, up from the 558-test
CP13 baseline. Existing console rendering, domain, web request-protection and
full-value page/action tests all remain in that run.

**Defects closed:**
- `KnownIssueService` previously captured repositories before its infinite loop,
  ignoring web configuration changes forever. Each pass now snapshots the current
  list; an active pass finishes its original snapshot and the next pass sees
  replacement/deduplicated sources. New
  `KnownIssueServiceTests.RefreshPass_UsesUpdatedConfigurationWithoutChangingAnActivePass`
  checks both passes, duplicate repositories and an empty configuration.
- Wide failure-history tables overflowed the narrow browser document.
  `.data-table` now contains horizontal overflow. The rebuilt embedded stylesheet
  was exercised at a 353px viewport: document width 338px; table client width
  290px with 534px of horizontally scrollable content.
- Added
  `ServeHostTests.HeadlessRuntime_DiscoversIngestsAndAnalyzesWithoutPageRequests`.
  The actual composed poller discovers build 20, ingestion completes it,
  automatic analysis saves the complete diagnosis and health evaluates without
  any page request. Readiness, service liveness, shutdown and exclusive database
  access afterward are asserted. An optional internal client-factory injection
  supplies controlled HTTP without changing production defaults.

### Complete worksheet audit

Test classes below are in `src/Tiger.Tests`; the browser observations used the
running Kestrel UI, not rendered-component names as a proxy for behavior.

| ID | Concrete delivered behavior and evidence |
|---|---|
| NAV-1 | Navigated all seven areas; actual back/forward/reload retained investigation URLs. `WebShellTests.Landing_RendersShellWithNavigationToAllSevenAreas` and return-path tests cover shared navigation. Services continued independently of the page. |
| BLD-1 | Build list showed separate outcome/ingestion state and scoped detail links. `BuildPagesTests.List_ShowsResultAndIngestionSeparately` and `Prioritization_EnqueuesIncompleteBuildsOncePerCooldown` cover displayed state and bounded priority signaling. |
| BLD-2 | Browser `repo:fixture` filter survived build/failure/analysis navigation; no-match recovery was explicit. `BuildPagesTests` covers canonical field forms/help/clear; existing filter tests cover operators and saved console format. |
| BLD-3 | Build 10 showed identity, source/branch, tests/jobs/Helix/analysis and 2-of-4 navigation. `BuildPagesTests.Detail_CompleteBuild_ShowsFailuresAndListNavigation` and missing-list-context cases cover the complete view. |
| BLD-4 | Build 10 linked run 100/result 1 into the selected occurrence with the original build/list context. `TestFailurePagesTests.Detail_UsesSameExperienceForLatestAndSelectedOccurrence` covers both modes. |
| BLD-5 | Browser rendered both cached job messages with all-severity/wrap-off controls. `DiagnosticsPagesTests.Jobs_GroupRecordsAndFilterSeverityWithoutTruncatingMessages` and `Jobs_RealTenIssueLimitAndExpansionKeepAllDisplayState` cover severity, full messages and actual cap expansion. |
| BLD-6 | Build/failure navigation exposed the synthetic deadletter item, exit 123, console and cached file links. `DiagnosticsPagesTests.Helix_RealFifteenItemLimitExpandsAndDeduplicatesWithinTheSource` covers the real web cap and expansion. |
| BLD-7 | Browser queued build 11 normally and build 10 force-full, showing running/queued, failed and complete states. `AnalysisPagesTests.BuildDetail_EmbedsAnalysisSummary` and queue/service-stopped tests cover existing, absent and unavailable actions. |
| TST-1 | Global list aggregated one exact `Fixture.Fails<T>` row with two failing builds; detail identified latest cached scope. `TestFailurePagesTests` covers distinct organization/build counting and real name/history windows. |
| TST-2 | Browser inclusion/exclusion expression resolved that same row; default Helix exclusion and round-trip semantics are asserted by `Queries_FilterAndCountDistinctSourceBuilds` and `List_RendersAggregateIdentityAndDefaultHelixExclusion`. |
| TST-3 | Compared complete latest and selected-current error text in the browser; older occurrence retained `old failure` instead of silently substituting latest. Full error/stack, branches, counts and deadletter data were visible. Existing contextual detail/wrap tests assert complete output. |
| TST-4 | Shared history linked both builds with origin/filter return context. `TestFailurePagesTests.Navigation_PreservesOccurrenceOriginWrapAndFilteredReturnThroughBuildDetail` covers the full round trip; narrow browser overflow was fixed and rechecked. |
| HLX-1 | Compared the full shared diagnostic text in embedded failure and dedicated Helix views, apart from the contextual detail link. `DiagnosticsPagesTests.Helix_ExplicitFileStatesExitCodesAndUnsafeConsoleFallback` and missing-metadata cases cover unavailable files/metadata and unsafe links. |
| ANL-1 | Analysis list linked the same build analysis with saved status/diagnosis; production empty directory showed No analyses yet. `AnalysisPagesTests.List_ShowsRecentAnalysesLinkedToSharedDetail` asserts the complete recent list. |
| ANL-2 | Build and standalone paths showed the same diagnosis and build context. `AnalysisPagesTests.Detail_KnownIssue_LinksNewAndOldFormatsAndKeepsPlainLines` and `Detail_LegacyTruncatedDiagnosis_IsRecoveredFromTranscript` verify known-issue links/full legacy recovery. |
| ANL-3 | Separate normal/full confirmation, duplicate joining and failure/recovery were exercised; successful full request retained `full=True`. Both entry paths reach the shared composer; no work is queued by ordinary page loads. |
| ANL-4 | Browser showed the 10,000-character transcript notice and downloaded the complete file ending in `TAIL`. Moving the synthetic transcript produced 404 Transcript not available. `AnalysisPagesTests` also covers missing/outside-root downloads. |
| HLT-1 | Browser opened filesystem-discovered repository/pipeline reports; production empty directory showed No health reports yet. `HealthPagesTests.Index_Current_History_AndHistoricalSource_HaveCompleteViews` verifies full views. |
| HLT-2 | Running evaluation retained the old report; duplicate request joined the same operation. Failure preserved the report and recovery saved the controlled healthy Markdown. `HealthPagesTests` covers manual/scheduled joining in both directions. |
| HLT-3 | Browser preview warned public/anyone-readable and showed the exact snapshot. Cancel invoked publisher zero times; confirm/replay invoked it once and returned the controlled URL. Injected permission failure remained Failed on replay, without republishing. |
| HLT-4 | Stable historical link returned exact saved source and rendered history; missing timestamp returned 404. `HealthPagesTests.Empty_MissingState_RetainedAwayRun_AndUnknownReport_AreExplicit` covers retained-away files. |
| AGT-1 | Controlled live list showed Tiger tracking separately from GitHub task state; missing `gh` and authentication failure were explicit errors (not empty results). `AgentPagesTests.List_RefreshesEveryState_AndQueriesTigerTrackingSeparately` covers state refresh. |
| AGT-2 | Task detail displayed Tiger origin and a client-side PR link with `_blank`/`noopener noreferrer`. `AgentPagesTests.Detail_Refreshes_LinksPrInClient_AndRejectsUnsafePrUrls` covers complete refreshed detail and unsafe URLs. |
| AGT-3 | Browser rendered safe task logs and exact source; raw script nodes and `javascript:` links were absent. `AgentPagesTests.Logs_RenderSafely_Refresh_Source_FullContent_AndDisplayCap` covers capped/full content and explicit failures. |
| AGT-4 | Both browser composers were compared against the entire final prompt. Empty analysis instructions worked; empty test instructions failed native/server validation (400). Cancel did not submit; successful analysis/test submissions tracked two sessions; replay while blocked did not duplicate. Failed submission stayed failed and did not add tracking. `AgentComposerTests` covers complete prompts, tampering, disconnect and tracking failures. |
| CFG-1 | Browser showed actual synthetic path, read-only interval/window, type/repository controls and all-repositories semantics. `ConfigurationPagesTests.Index_ShowsSettingsSourcesRepositoriesAndAllRepositories` asserts full output. |
| CFG-2 | Browser added/deleted a source, added/removed a repository and changed type; independent disk read verified persisted JSON. Seven real mutation signals were counted; a separate all-worker host actually backfilled the added source. Stale/duplicate 409, invalid 400 with retained draft, cancel/no signal and last-repository warning were exercised. Tests cover external-edit/save conflicts and copy-on-write isolation. |
| OPS-1 | Observed actual worker logs, 500-entry bound, Problems filter, pause/latest and retained scroll anchor (0px displacement after another poll). Stopping the server displayed disconnected/retrying without discarding history; restarting cleared disconnection and explicitly identified new process history. `StatusPageTests` covers sequence gaps, eviction and lifecycle independence. |
| RUN-1 | Console and serve use the same seven-service `TigerRuntime`; actual all-worker fixture and `TigerRuntimeTests.StartAsync_ComposesSevenServicesOnceAndStartsInOrder` verify composition. |
| RUN-2 | Actual poller -> ingestion -> automatic analysis completed build 20 without page requests, both in the controlled running host and the new headless integration test. Existing wiring/retry/priority tests remain passing. |
| RUN-3 | Actual initial/config-triggered backfill, known-issue issue 99 caching, scheduled health activity and removal of an out-of-window seeded build were observed. New known-issue regression proves the next pass sees edited sources; existing health/retention/ingestion tests cover scheduling and readiness behavior. |
| RUN-4 | Production second owner exited 1 naming the current PID/URL; loopback listeners were verified. `TigerOwnershipLockTests` and `ServeHostTests` cover exclusive ownership, busy port and resource release. |
| RUN-5 | Production serve started with closed/piped stdin and no browser. Invalid JSON and schema v1 exited 1 without prompting; JSON content and database hash were unchanged. Direct Ctrl+C printed Tiger serve stopped, removed owner metadata and released listener; all controlled fixtures stopped cleanly. Runtime tests cover partial-start and stop/dispose failures. |
| RUN-6 | Gated analysis, health, task and gist work survived navigation; duplicate POSTs joined active work or retained single-use results. Injected failures stayed truthful. Host tests and operation tests cover request disconnect/shutdown. Process-local tracking loss on restart is an explicit limitation, not durable execution/retry. |

### Acceptance journeys and shared ownership

| Journey | Observed result |
|---|---|
| 1. Headless/console lifecycle | Production no-stdin start/readiness and all-real-worker controlled discovery/ingestion/triage/maintenance; services continued while pages were elsewhere. Direct production Ctrl+C and fixture shutdown released ownership/ports/database. Console Builds/empty state/Escape/Q still worked. |
| 2. Investigation/navigation | Filtered Builds -> build 10 -> selected failure -> related builds/Helix -> analysis -> transcript; back/forward and deep-link reload preserved context. Latest and historical occurrence data remained distinct. |
| 3. Long work and repeats | Analysis running/queued/failure/full-success and health running/failure/success were observed; old health state remained during work. Duplicate clicks joined active work; navigation did not cancel it. |
| 4. Reviewed tasks | Exact complete analysis/test prompts, optional/required instructions, cancel, one submission per confirmation, local tracking and explicit auth failure were exercised with controlled `gh`. |
| 5. Health/public gist | Current/history source/rendered views, public snapshot review, cancel/no publication, one confirmed publication/URL and permission failure/replay were exercised with a controlled publisher. |
| 6. Configuration | Source/repo/type edits persisted; actual added-source backfill completed. Duplicate/stale/invalid/cancel and last-repository-to-all semantics passed. |
| 7. Failures/absence | Production empty cache; browser no-match/incomplete/expired build/missing transcript; controlled missing tool/authentication; actual dropped server/reconnect. Remaining per-file and cap boundaries are covered by complete-output endpoint tests. |

Reuse was checked in source and through these differing contexts, not just by
route existence: `BuildTable` serves list/history; `BuildDetail` owns all build
detail entry paths; `FailureDetail` serves latest/selected occurrences;
`HelixDetail` serves embedded/dedicated diagnostics; `AnalysisDetail` owns
embedded/standalone diagnosis and recovery; `AgentTaskComposer` serves both
instruction rules and exact-prompt workflows; `DocumentView`/`MarkdownView` serve
health, analysis and agent documents; `FilterEditor` and `StateNotice` provide
shared controls/feedback. Domain queries/actions and the console prompt builder
are reused too. No additional entry-point-specific copy or new exception was
introduced.

Structured `azdo`/`helix` command implementations are unchanged; their production
help still exposes the existing command families, and the full CLI/console tests
passed. Live external CLI calls were deliberately not made under the approved
controlled-integration boundary. README and architecture now describe delivered
operation/support behavior instead of unfinished shell placeholders.

## Checkpoint status

| Checkpoint | Status |
|---|---|
| CP00 - Preserve worksheet | Accepted |
| CP01 - Settle foundation design | Accepted |
| CP02 - Extract shared runtime | Accepted |
| CP03 - Add headless serve | Accepted |
| CP04 - Build web shell | Accepted |
| CP05 - Expose live status | Accepted |
| CP06 - Browse builds | Accepted |
| CP07 - Share test-failure views | Accepted |
| CP08 - Add job/Helix diagnostics | Accepted |
| CP09 - Add build analysis | Accepted |
| CP10 - Add health workflows | Accepted |
| CP11 - Browse agent tasks | Accepted |
| CP12 - Submit reviewed tasks | Accepted |
| CP13 - Manage configuration | Accepted |
| CP14 - Verify complete parity | Accepted |

## Stages and executable checkpoints

See [Checkpoint status](#checkpoint-status) for progress. Execute strictly in checkpoint order: each
checkpoint depends on acceptance of the previous one, even where individual
features could technically be developed independently. This is intentionally
not a parallel fleet; it keeps one coherent, verified implementation moving
forward.

### Checkpoint execution protocol

For each checkpoint:
1. The coordinator reads the current worksheet and accepted implementation,
   resolves decisions needed for this checkpoint with the user, and gives one
   fresh implementation subagent the checkpoint's bounded assignment. Include
   applicable worksheet IDs, shared-component owners, explicit exclusions and
   the verification gate. Use the existing worktree; do not create a new branch,
   session or PR per checkpoint.
2. The subagent implements only that checkpoint, adds relevant tests and runs
   the required checks. It reports changed files, behavior, verification evidence
   and blockers. It must not commit, start another checkpoint or spawn additional
   implementation agents.
3. The coordinator inspects the diff, checks shared-component reuse, and verifies
   the checkpoint's acceptance behavior and test evidence. Run the required test
   command and exercise the reachable web surface where applicable; an agent's
   success summary alone is not acceptance.
4. If a gate fails, keep the checkpoint open and send a bounded correction to
   the same agent. Do not skip the gate or move the problem into a later stage.
   Surface decisions or external validation blockers rather than claiming success.
5. Present a concise checkpoint handoff: deliverable, verification results,
   remaining limitations and the next checkpoint. Update the worksheet and SQL
   tracking, then stop for human review. Only explicit approval permits advancing;
   commit only when explicitly authorized.

One subagent per checkpoint means one owner for its implementation and same-task
fixes, not a second review subagent or a long-lived agent reused across unrelated
checkpoints. If a checkpoint proves too large, propose a bounded split with its
own acceptance gate before expanding the assignment.

### Stage 1: Foundation and first observable server

| Checkpoint | Subagent deliverable / scope | Verification gate before review |
|---|---|---|
| CP00 - Preserve worksheet | Add `docs/web-command-center.md`, link architecture/TODO, and preserve the existing backlog. Record checkpoint IDs and the screen/component maps. Documentation only. | Every screen/runtime worksheet ID has an owning checkpoint; shared views and review protocol remain explicit; links resolve. No application behavior changes. |
| CP01 - Settle foundation design | Present a focused stack/hosting proposal, localhost binding/port behavior, process-ownership guard, service lifetime, navigation/view-context contract, update mechanism and minimal web test approach. Record approved choices in architecture docs. Do not implement the server yet. | User explicitly resolves architecture choices before dependent code; design covers all seven services, headless startup, browser request protections and shared component ownership. No unexplained new feature scope. |
| CP02 - Extract shared runtime | Move dashboard service composition into one owned runtime/lifecycle used by the console. Preserve service wiring and existing behavior; include complete shutdown/disposal. RUN-1/RUN-2 and shared lifetime portions of RUN-3/RUN-5. No web pages. | Tests verify all seven services are composed once, discovery/ingestion/analysis wiring is preserved, startup failure cleans up and shutdown stops all workers. Existing console and background-service tests pass; console smoke check remains functional. |
| CP03 - Add headless serve | Register `tiger serve`, start the shared runtime and approved loopback-only host, expose a minimal readiness response, and implement process ownership, actionable startup errors and Ctrl+C shutdown. Remaining hosting portions of RUN-3 through RUN-5. No feature UI. | Start without stdin or a connected browser; readiness responds and runtime is active. Reject conflicting ownership; verify invalid config/outdated schema never prompt or delete data; verify non-loopback access is not exposed and shutdown releases resources. Use controlled fixtures for destructive/error-path cases. |
| CP04 - Build web shell | NAV-1, common navigation/history/error states, view-context/capability conventions, safe rendering and state-changing request protections. Add the page shell without prematurely implementing domain pages. | Browser smoke test verifies navigation and deep-link infrastructure; unfinished destinations are clearly unavailable rather than success-shaped placeholders. Tests exercise baseline rendering/request protections and explicit error states. No unused universal component framework. |
| CP05 - Expose live status | OPS-1 using the actual shared runtime service log: bounded history, severity filter, follow/pause/latest and reconnect feedback. | Observe real worker messages in the browser; scrolling back pauses follow; severity filtering and reconnect behave correctly. Closing/reopening the tab does not restart workers or stop ingestion. This is the first operational end-to-end server checkpoint. |

### Stage 2: Read and investigate failures

| Checkpoint | Subagent deliverable / scope | Verification gate before review |
|---|---|---|
| CP06 - Browse builds | BLD-1 through BLD-3: shared build summary/table/detail, filtering/help, list context and ingestion visibility/prioritization. Links to unimplemented diagnostics/actions remain clearly unavailable. | Filter URL round-trip, deep-link reload, back/forward and next/previous preserve context. Incomplete builds are not reported as clean successes; prioritization does not repeatedly enqueue on refresh. Empty, filtered-empty and expired-build cases are exercised. |
| CP07 - Share test-failure views | BLD-4 and TST-1 through TST-4, excluding task submission. Resolve source identity and latest-versus-occurrence semantics before implementation. Use one contextual failure-detail component and existing shared build views. | Navigate from both global Tests and a build to the same shared failure experience; verify origin/context differences and correct labels/data. Exercise inclusion/exclusion filters, default Helix exclusion and related-build navigation across source identities. No copied failure markup/query logic. |
| CP08 - Add job/Helix diagnostics | BLD-5, BLD-6 and HLX-1: grouped issues, severity/wrap/expansion and one contextual Helix detail/file-link implementation used by build and failure views. | Both entry paths render consistent Helix diagnostics; deadletters, exit codes, missing files and console/file links behave correctly. Timeline severity filtering works and caps/remaining messages are explicit. |
| CP09 - Add build analysis | BLD-7 and ANL-1 through ANL-4, excluding task submission. One analysis-detail/diagnosis view from build/list contexts, transcript access and normal/force-full queue actions. Apply RUN-6 to accepted analysis work. | Enter through both Builds and Analysis; verify full available diagnosis, known-issue links and legacy recovery. Queue/re-run/force-full are distinct, progress/errors are observable, duplicate clicks are controlled and accepted work survives navigation/disconnect. Missing/large transcripts are handled explicitly. |

### Stage 3: Complete control workflows

| Checkpoint | Subagent deliverable / scope | Verification gate before review |
|---|---|---|
| CP10 - Add health workflows | HLT-1 through HLT-4: report index/current state, history, shared rendered/source viewer, asynchronous rerun and explicitly confirmed public-gist publication. Apply RUN-6 and coordinate manual/scheduled evaluations. | Browse current/historical reports, toggle source/rendered and exercise missing files. Rerun survives navigation without duplicate evaluators. Gist cancellation performs no publication; confirmed publication returns its URL, with failure behavior covered using controlled external-service responses. |
| CP11 - Browse agent tasks | AGT-1 through AGT-3: live task list/detail/logs, refresh, Tiger-origin indicator and browser-side PR links. Reuse shared viewing/status components. | Controlled `gh` responses cover task states, refresh, logs, missing tools/authentication errors and Tiger tracking. Open PR navigates the client browser rather than launching a browser on the server. |
| CP12 - Submit reviewed tasks | AGT-4 and task actions on test/analysis pages. One contextual composer; exact final-prompt review, required/optional instruction rules, submit/cancel, duplicate protection and tracking. Apply RUN-6. | Both entry points reuse the composer with correct context; tests compare the complete prompt. Cancel submits nothing; one confirmation creates one task and tracks the returned session. Failures are explicit and a refresh cannot resubmit. Verify safely without creating real external tasks unless explicitly approved. |
| CP13 - Manage configuration | CFG-1/CFG-2: shared display/forms for sources/repos/types, validation, coordinated persistence, running-service effects and backfill request. Poll interval/window remain display-only for parity. | Add/remove/update sources and repos/types in a test data directory; verify persisted config and actual backfill signaling. Exercise duplicate/stale edits, cancellation, invalid input and all-repositories semantics without mutating the user's normal config. |

### Stage 4: End-to-end parity checkpoint

| Checkpoint | Subagent deliverable / scope | Verification gate before review |
|---|---|---|
| CP14 - Verify complete parity | Audit every worksheet row against delivered behavior, run the acceptance journeys below, close tightly coupled migration defects and finalize run/support docs. Retain console and structured CLI. Do not add deferred features. | All previous checkpoints accepted; every worksheet ID mapped to evidence or an explicitly approved exception. Full required test command passes, browser journeys and headless runtime lifecycle pass, console/CLI regressions are checked, and shared-view reuse is verified across entry points. External evidence gaps remain blockers, not implied passes. |

Completion of a stage is a useful milestone, but does not collapse the reviews
between its checkpoints. CP03 proves headless hosting, CP05 proves an observable
running system, CP09 proves investigation, CP13 completes control workflows, and
CP14 proves migration parity.

## Validation and review gates

Each checkpoint includes its own focused tests; validation is not
postponed until CP14. Use existing test coverage as behavioral evidence:
`BrowserUITests`, `PanelRendererTests`, `AnalysisBrowserTests`,
`AgentTaskPageTests`, config/database tests and background-service tests.
Console rendering tests remain in place; web tests must exercise the actual web
surface and underlying actions rather than comparing terminal output.

Every feature review checks the shared-view map: new entry points reuse the
owning component, contextual differences are explicit, and exceptions include
their justification. Add focused behavioral coverage across consumers: for
example, enter test detail through both Builds and Tests, verify the same failure
content/actions while preserving each origin, and verify latest/occurrence
labeling and instruction requirements. Exercise meaningful context variations,
not just whether two routes reference a component with the same name.

Before presenting a code item, run `dotnet test --nologo` as required by the
repository. Add focused coverage for new hosting/web behaviors using the chosen
stack's normal testing facilities.

Acceptance journeys:
1. Start `tiger serve` without stdin or a browser; confirm ingestion, automatic
   triage, health/known-issue work and retention run. Open/close/reconnect pages;
   work continues. Stop cleanly, then exercise the console alternative.
2. Filter Builds -> build -> failed test -> related builds/Helix -> analysis ->
   transcript; use back/forward and reload deep links without losing context.
3. Queue/re-run/force-full analysis and health evaluation; distinguish accepted,
   running, failed and complete work. Exercise repeated clicks and disconnects.
4. Create tasks from both test and analysis contexts; inspect exact prompts,
   required/optional instructions, cancel, submit once and see Tiger tracking.
5. Browse current/historical health reports and publish only after an explicit
   public-gist confirmation.
6. Edit sources/repos/types, verify persisted config and backfill response; check
   duplicate/stale edits, all-repositories semantics and invalid input.
7. Exercise no data, no matches, incomplete ingestion, expired builds, missing
   files, unavailable external tools/credentials and dropped server connection.

Framework, hosting, update transport and the operation-tracking design are fixed
by [Foundation design (CP01)](#foundation-design-cp01). Exact API route shapes,
detailed visual design, paging mechanism and per-operation tracking scope remain
decisions for the relevant implementation items. No commitment to a SPA, frontend
package ecosystem, MCP server delivery, remote hosting or schema redesign is made
by this worksheet.
