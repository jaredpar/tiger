# Tiger — TODO

Work items for building the Tiger infrastructure management CLI.
Items are ordered by dependency — work top-to-bottom.

## Current model selection item

- [x] **fusion-model-selection** — Use Copilot Fusion with the runtime's default
  tier for build analysis and health reports instead of pinning a specific model.
  Leave GitHub agent task submission unchanged.

## Current distribution item

- [x] **nuget-global-tool** — Publish the live CLI as the `Basic.Tiger` NuGet
  global tool (command `tiger`) after successful validation of every push to
  `main`. Use trusted publishing and Git-tag-derived patch increments,
  starting at `0.1.0`. Verify package installation and document publisher setup.

## Current item

- [x] **blocking-agent-submit** — Confirming an agent task review now blocks the
  POST until `gh agent-task create` and Tiger tracking finish. Success redirects to
  `/agents/{sessionId}`; failure re-renders the review inline without a retry button.
  Removes the interim "Running, reload to check" page. Implemented; awaiting human
  review before committing.

## Previous performance item
- [x] **failure-page-performance** — Test failure pages took ~9 s because the
  "Builds with this failure" query used a per-build correlated subquery and SQLite,
  lacking planner statistics, chose the outcome index over the title index. Run
  `PRAGMA optimize` on open and after retention, and make the history query
  non-correlated. No schema change. Implemented; awaiting human review before committing.

  ## Previous configuration item

- [x] **configuration-redesign** — Rebuild Configuration with General settings,
  Repositories and Pipelines list views; consistent Add/Edit Save/Cancel dialogs,
  delete confirmations, editable polling/retention settings and read-only custom
  startup session display. Preserve source/filter semantics, persistence and
  request protections. Implemented; awaiting human review before committing.

## Previous ingestion item

- [x] **ingestion-no-timeline** — Builds rejected during pipeline validation return
  HTTP 204 for their timeline; ingestion parsed the empty body as JSON and abandoned
  them after five attempts. Treat 204 as "no timeline", store the build's validation
  errors as "Pipeline validation" timeline issues, and add actionable sign-in/access
  hints to 401/403/credential ingestion errors. Retry policy unchanged.
  Implemented; awaiting human review before committing.

## Previous navigation item

- [x] **build-details-navigation** — Replace build-detail text navigation with compact
  accessible arrow controls and a position counter. Link the build ID, organization
  and project using standard link styling, and link the PR author while preserving
  its typography and color. Implemented; ready for pull request review.

## Previous dashboard session item

- [x] **dashboard-test-sessions** — Add repeatable `dashboard --session <name>`
  instances for concurrent worktree testing: independent data/configuration,
  first-use config/credential copy, remembered automatic loopback ports,
  session-scoped reset, browser-cookie and agent-path isolation. Preserve ordinary
  dashboard behavior. Implemented; awaiting human review before committing.

## Previous restructuring item

- [x] **separate-applications** — Split live-only `tiger` and web-only `dashboard`
  into independent executables backed by minimal `Tiger.Core`. Delete the terminal
  UI and old management commands; retain only `dashboard reset`, which clears the
  database and SQLite sidecars while preserving config/reports/logs. Add root
  dashboard launchers, preserve agent skill execution and verify independent outputs.
  Implemented; awaiting human review before committing.

The older backlog below is preserved as historical planning. References to console
commands are not current supported functionality; future management features belong
in web pages.

## Phase 1: Foundation — Rename & Restructure

- [x] **rename-solution** — Rename `Pipeline.slnx` → `Tiger.slnx`. Rename projects:
  `Pipeline` → `Tiger`, `Pipeline.Core` → `Tiger.Core`, `Pipeline.Mcp` → merged into Tiger.
  Update all namespaces from `Pipeline.*` → `Tiger.*`. Tool command name becomes `tiger`.
  Drop `Scratch` project or rename to `Tiger.Scratch`.

- [x] **cli-framework** — Convert from single-shot command app to a long-running application
  using Spectre.Console (or similar). Add subcommand routing, interactive menus, and the
  ability to keep running (hosting the poller + MCP server). Existing AzDO/Helix query
  commands persist as one-shot subcommands (e.g. `tiger azdo builds` still works exactly
  as today). This is the foundation for `tiger status`, `tiger report`,
  `tiger mcp serve`, etc.

- [x] **config-system** — Create config at `~/.tiger/config.json`. Schema supports a list of
  AzDO org/project pairs to monitor, plus poll interval. Replace hardcoded
  `dnceng-public`/`public` defaults with config-driven values.

- [x] **sqlite-schema** — Design SQLite schema at `~/.tiger/tiger.db`. All tables keyed by
  `(organization, project)` so we can monitor multiple AzDO instances. Core tables:
  `builds`, `test_runs`, `test_results`, `flaky_tests`.

- [x] **data-source-interface** — Extract `IBuildDataSource` interface from `AzdoClient`
  (analysis-oriented methods: builds, test failures, test summary). Implement it on both
  `AzdoClient` (live) and a new `SqliteBuildDataSource` (cached). Consumers use the
  interface so they work seamlessly against either backend.

## Phase 2: Background Poller

- [x] **poller-service** — `BackgroundService` that polls each configured AzDO org/project
  for completed builds. Tracks watermark (last-seen build ID) per org/project in SQLite.

- [x] **poller-ingestion** — On new completed build: fetch test runs + test results via
  `AzdoClient`, insert into SQLite.

- [x] **poller-lifecycle** — Poller starts automatically when tiger runs. Add `tiger status`
  command showing poller health, last poll time, build count.

## Phase 3: Agent-Powered Health Reporting

- [ ] **health-command** — `tiger health` opens an interactive agent chat session using the
  copilot-sdk. The user provides a prompt describing which builds/tests they're interested
  in (e.g. "show me the health of roslyn CI this week"). The agent queries the SQLite DB
  via sqlite3 using the tiger-ci-data skill and generates a health report. Chat continues
  until the user types `quit`.

- [ ] **health-skills** — Ensure all tiger skills are available to the agent session so it
  can query builds, tests, timeline issues, and helix data.

## Phase 4: Flaky Test Detection

- [ ] **flaky-detection** — Query SQLite for tests that flip pass↔fail on the same branch
  within a configurable window. Mark them in `flaky_tests` table.

- [ ] **flaky-pr-comments** — When a flaky test is detected in a PR build, post a comment
  on the PR via `gh pr comment`.

- [ ] **flaky-issue-filing** — For persistent flaky tests (above threshold), file a GitHub
  issue with failure history.

- [ ] **flaky-fix-prs** — (Stretch) Open PRs to skip/quarantine flaky tests.

## Phase 5: Reporting

- [ ] **report-top-failures** — `tiger report failures` — top N failing tests across
  recent builds, grouped by test name.

- [ ] **report-infra-flakiness** — `tiger report infra` — infrastructure failures
  (timeouts, machine issues, helix work item failures).

- [ ] **report-trends** — `tiger report trends` — failure rate over time (daily/weekly).

## Phase 6: MCP/HTTP Server & Copilot Console

- [ ] **mcp-http-server** — Serve MCP tools over HTTP (Kestrel). Starts with the main
  process. `tiger mcp serve` prints the port/URL for manual connection.

- [ ] **mcp-sqlite-tools** — MCP tools to query SQLite: list flaky tests, failure history,
  build status, search test results.

- [ ] **mcp-live-tools** — Keep existing AzDO/Helix MCP tools for live queries. Adapt to
  Tiger naming and multi-org config.

- [ ] **mcp-skills** — Skill definitions for manual triage workflows (investigate failure,
  mark as known flaky, correlate with infra issues).

### Web command center (`tiger serve`)

The web command-center migration is tracked separately in
[web-command-center.md](web-command-center.md) (worksheet IDs and checkpoints
CP00–CP14). It supersedes nothing silently: the backlog items above are preserved
as-is.
