# Tiger

Tiger provides two separate applications: a live-service CLI (`tiger`) for AzDO/Helix queries and actions, and a local web dashboard (`dashboard`) for cached investigations, polling, analysis, health reports and GitHub agent tasks. Both use a minimal `Tiger.Core` library. The terminal dashboard has been removed.

See `docs/architecture.md` for full design details and `docs/todo.md` for the work plan.

## Install the global tool

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
(includes the required runtime and `dotnet tool` commands), then install the
live CLI from NuGet.org:

```
dotnet tool install --global Basic.Tiger
tiger --help
```

The package is named `Basic.Tiger`; the installed application is **`tiger`**.
Ensure the .NET global tools directory is on PATH (`~/.dotnet/tools`, or
`%USERPROFILE%\.dotnet\tools` on Windows). Upgrade with:

```
dotnet tool update --global Basic.Tiger
```

Only the live AzDO/Helix CLI is distributed in this package, including its
dependencies and agent skill files. The web dashboard remains a separate
application built and run from source. Authentication prerequisites below
also apply to the installed CLI.

## Prerequisites

Install the .NET 10 SDK and Git to build and run from this repository.

1. Be connected to the VPN.
2. This tool uses Azure Identity for authentication — use `az login` to authenticate. You can also use `az account set -s <subscription name>` to set the subscription.

## Building

```
dotnet build Tiger.slnx
```

## Running from source

Use the launcher in the repository root as the primary local entry point.
Every invocation fetches from GitHub (`origin`), fast-forwards the current branch
to `origin/main`, builds the selected application, and runs it with all supplied arguments.
If updating or building fails, the launcher stops without running Tiger.

From Command Prompt:

```cmd
tiger.cmd azdo --help
```

From PowerShell:

```powershell
.\tiger.cmd azdo --help
```

From Bash (Linux/macOS or Git Bash):

```bash
./tiger.sh azdo --help
```

Omit CLI arguments to show help. Start the web dashboard with `dashboard.cmd`
(or `.\dashboard.cmd` in PowerShell) or `./dashboard.sh` in Bash. Add `--port 5200`
to change its port. All launchers resolve the repository from their own location
and return the application's exit code.

To run from source directly without automatically updating from GitHub:

```
dotnet run --project src/Tiger -- azdo --help
dotnet run --project src/Tiger.Dashboard -- --port 5199
```

### NuGet publishing

After build, tests and a local package installation check succeed, every push to
`main` publishes `Basic.Tiger` to NuGet.org, including pushes from merged PRs.
PR validation also checks packaging but never receives publishing credentials.
The version is the latest `v*` Git tag with its patch component incremented
(`0.1.0` when no tag exists). After pushing the package, the job creates the
`v<version>` tag and a GitHub release, which become the baseline for the next
publication. To bump the major or minor version, push a new baseline tag (for
example `v0.2.0` makes the next publication `0.2.1`).
Publishing jobs run one at a time, with up to 100 waiting jobs; GitHub cancels
additional jobs if the queue fills, and their execution order can differ from
push order. If a package is published but its tag is not created, create the
missing tag at the published commit before the next publish.

One-time setup by the package owner:

1. Confirm ownership/availability of the `Basic.Tiger` package ID on NuGet.org.
2. Create a NuGet.org **Trusted Publishing** policy for repository owner
   `jaredpar`, repository `tiger` and workflow filename **`pr-validation.yml`**
   (not the full path). Leave environment empty; this workflow does not use one.
   Scope the policy to `Basic.Tiger` and allow both creating the initial package
   and publishing new versions.
3. Add repository Actions secret **`NUGET_USER`** containing the NuGet.org
   username (profile name, not email) that authenticates under the policy.

The publishing job uses `NuGet/login@v1` with GitHub OIDC (`id-token: write`) to
obtain a short-lived API key immediately before pushing. No long-lived NuGet API
key or source version commit is needed. See
[NuGet trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing)
for policy ownership and activation details.

### Web dashboard

`dashboard` runs the web UI and all background services and
never reads stdin. It listens on `http://127.0.0.1:5199` only (never on other
interfaces); use `--port <n>` to choose another port. If the port is busy it
exits with an error instead of picking another one. `GET /ready` returns
`200 ready` once the background services are running (`503 not ready`
otherwise). Press Ctrl+C to stop.

Opening `http://127.0.0.1:5199/` in a browser shows the complete web command center:
Builds, Tests, Health, Analysis, Agents, Configuration and Status. Builds link to
failed tests, cached job issues, failure-associated Helix items and analysis.
Filters and investigation context travel in URLs, so deep links, reload and
browser back/forward work. List windows and display limits are labeled; these
pages do not imply a complete live pipeline/Helix browser.

The dashboard owns all seven background services. Closing
the browser does not stop discovery, ingestion, automatic analysis, health,
known-issue refresh, retention or backfill. Only Status updates automatically
(every five seconds); reload other pages to see new data or operation results.
Status keeps the last 500 log entries, supports severity filtering and
pause/follow, and reports disconnection/restart without silently clearing context.
Readiness means the runtime started, not that every external service is healthy.

The Tests list aggregates exact test names across sources and defaults to hiding
Helix work-item pseudo-tests. Its URL filter supports, for example,
`test:Foo,!Bar,!Baz repo:roslyn helix:on`; Filter help describes matching and caps.
Opening a test from this list shows the latest cached failure across all sources.
Opening one from a build shows that exact run/result occurrence, with a separate
latest-failure link. Both use the same failure detail and linked build history.
Publish secret gist shares a failure outside the local dashboard: it previews a
self-contained Markdown snapshot (severity, occurrence, error, full stack trace and
recent failing builds, linking only to AzDO, GitHub and Helix) and creates an
unlisted gist through `gh` only after confirmation. Anyone with the link can read it.

Health lists filesystem-backed repository/pipeline reports, their current state
and saved runs. Rendered/source views show the first 10,000 characters with a full
report link. Re-runs join an evaluation already active for that report, including
scheduled evaluations, and retain the current state until a new result is saved.
Public gist publication requires reviewing and confirming an exact snapshot;
Cancel publishes nothing. Accepted evaluations and publications continue across
navigation. Reload to see their results; operation tracking is lost on restart.

Agents reads live GitHub task snapshots through `gh`, separately identifying tasks
submitted by Tiger. Both test failures and analyses use an exact-prompt review
before task submission. Test instructions are required; analysis instructions
are optional. Cancel submits nothing, and replaying a confirmation cannot submit
again. Accepted work belongs to the server, not the browser request. Reviews,
duplicate protection and operation notices are process-local; after a restart or
an ambiguous external failure, check GitHub before starting a new submission.

Configuration shows the actual config path and custom startup session name, when
using `--session`. General settings, **Repositories** and **Pipelines** use
consistent Add/Edit dialogs with Save/Cancel and explicit delete confirmations.
Pipelines are Azure DevOps organization/project sources, not individual pipeline
definitions. Repository filters belong to a pipeline source and support GitHub
or Azure Repos (TfsGit); editing a pipeline preserves its filters.

Poll interval (seconds) and ingestion/retention window (days) are editable.
Changes apply on subsequent service passes; an active polling sleep is not
interrupted. Source/filter changes and window changes request full-window
backfill; interval-only edits do not. Active worker passes finish with their
existing source snapshot (known issues refresh every 15 minutes).
Reducing the window allows normal retention to remove older cached builds,
tests and analyses; saving does not run cleanup immediately.

An empty repository list means **all repositories**, including after deleting
or moving the last filter. Dialogs warn before broadening that scope. Stale tabs
and external config edits are rejected rather than overwritten; restart after
editing `config.json` outside the web interface. Deleted pipelines' cached data
remains until retention. The displayed startup session name is read-only;
select a different session when starting the dashboard, not by editing config.

```
dashboard
dashboard --port 5200
```

This is a **local, single-user interface using the server process's credentials**,
not a remotely authenticated service. Do not expose it through a proxy/tunnel.
Requests require a `Host` of `127.0.0.1:<port>` or `localhost:<port>`; mutations
also require same-origin requests and antiforgery tokens. No credentials are
edited or returned by the web UI. `tiger azdo` and `tiger helix` run independently
of dashboard configuration, database schema and ownership locks. They retain their
existing output interfaces; retry/download commands are not new web actions.

Dashboard startup never prompts: an invalid `config.json` or outdated database
schema makes it exit with code 1 and leaves all data in place. Fix invalid JSON at
the printed path. Back up an outdated database before explicitly resetting it.

### Repeatable test sessions

Run a separate dashboard from any worktree without disturbing the main instance:

```powershell
dotnet run --project src\Tiger.Dashboard -- --session blah
```

The first start creates `~/.tiger/sessions/blah/`, copies `config.json` and optional
`helix.txt` once, and starts a fresh database. If the main config is absent, it saves
the normal defaults instead. The printed loopback URL uses an automatically
allocated port, remembered for subsequent starts. Stop with Ctrl+C, rebuild, and
run the same command to resume the same data and URL. Session edits never change
the main config; deleted session config/credentials are not recopied.

Names contain 1–64 ASCII letters, digits, hyphens or underscores, must start with
a letter or digit, and are normalized to lowercase. Names are not worktree-specific:
another worktree can resume `blah` after its previous process stops.
`TIGER_HOME` changes the parent root, so a custom root stores sessions under
`<TIGER_HOME>/sessions/blah/`. Session metadata is stored in `session.json`.

If a remembered port becomes busy, startup fails without moving the session.
Override it explicitly to remember a new port after successful startup:

```powershell
dotnet run --project src\Tiger.Dashboard -- --session blah --port 5301
dotnet run --project src\Tiger.Dashboard -- reset --session blah
```

Session reset deletes only that session's database and SQLite sidecars; its URL,
config, credentials, reports and logs remain. It works despite invalid session
config, metadata or schema. Different code revisions may require incompatible
schemas: use a different session name or back up and explicitly reset the selected
session. Normal startup never deletes data.

Named sessions isolate data, ownership locks, browser antiforgery cookies, and
agent data paths. They do not change global Copilot skill registration. Azure and
GitHub still use your account authentication; polling and analysis run normally,
and requested external actions are real, not sandboxed. Restarting preserves data
and URL, not in-flight operations or browser form tokens; refresh stale forms.
Plain `dashboard` retains its existing data directory and default port 5199.
Use direct `dotnet run` commands to test the exact worktree revision; root launchers
fetch and fast-forward before building.

### Resetting the dashboard database

`dashboard reset` is the dashboard's **only subcommand**. It deletes `tiger.db`,
`tiger.db-wal` and `tiger.db-shm` without prompting; the next normal dashboard
startup recreates the database. Configuration, reports, analysis logs, agent-task
files and credentials are preserved, even if they refer to old database entries.
It works with invalid configuration or an outdated schema and succeeds if the
database is already absent. It refuses while another process owns the data
directory and reports filesystem failures with a nonzero exit code.

Run `dashboard.cmd reset` on Windows or `./dashboard.sh reset` in Bash (these
launchers update and build first). To run without updating:

```
dotnet run --project src/Tiger.Dashboard -- reset
```

The former `config`, `status`, `poll`, `db` and `health` command groups are removed.
Use existing dashboard pages or edit `config.json` while the dashboard is stopped;
new management pages are outside this change. The live CLI never opens SQLite,
including `azdo download-dumps --run-id`, which now resolves runs through live AzDO.

### Web troubleshooting

| Symptom | Action |
|---|---|
| Port already in use | Stop the intended listener or choose `--port`; Tiger never silently chooses another port. |
| Another Tiger process owns the data directory | Stop the owning dashboard (or older Tiger process) normally, or choose another `--session` name / `TIGER_HOME`. The lock, not a leftover owner JSON file, is authoritative. |
| Tool, authentication or permission error | Install/sign in to `gh` for GitHub workflows; verify Azure credentials and required access for ingestion. Read the page error and Status. An error is not an empty successful result. Ingestion errors caused by HTTP 401 or failed Azure sign-in say to run `az login` and restart; HTTP 403 means the signed-in account lacks project access. |
| Status warns "pipeline validation failed, no jobs ran" | Not a Tiger error. The build's YAML was rejected before any job ran (for example a missing template or required parameter), so AzDO has no timeline. Tiger completes ingestion and records the validation errors as build errors under "Pipeline validation". |
| Missing build/report/transcript/files | Refresh the originating page. Retention or external cleanup can remove cached data and files behind an open tab; Tiger cannot reconstruct a missing file from its link. |
| Queued/running work seems unchanged | Reload its result page; only Status polls. A previous report stays visible during health evaluation. |
| Status says disconnected | Check that `dashboard` is still running at the same port. Status retries every five seconds and identifies a restarted process; other pages need reload. |
| Configuration conflict | Review the current values before resubmitting. For external file edits, restart to load them first. Invalid drafts are retained and nothing is saved. |

### Data directory and ownership

Tiger keeps its configuration, database and artifacts in `~/.tiger`. Set the
`TIGER_HOME` environment variable to use a different directory for every command
(it is created if missing).

Only one dashboard process may own a data directory. Server startup and reset
hold an exclusive `tiger.lock` and describe themselves in `tiger.owner.json`.
A second owner exits with an error naming the running process. The protocol is
compatible with older Tiger service owners. Live CLI commands do not take this lock.

## Waiting for Azure DevOps pipelines and jobs

```
tiger azdo wait 12345 --org dnceng-public --project public
tiger azdo wait 12345 --job-name "test"
tiger azdo wait 12345 --job-id "11111111-1111-1111-1111-111111111111"
tiger azdo wait 12345 --job-name "test" --poll-interval 15 --timeout 3600
```

The positional ID identifies a specific pipeline run (build), not a pipeline
definition. Without job filters, waits for the entire run. `--job-name` matches
display names by case-insensitive substring and waits for **all** matching jobs.
`--job-id` selects the exact timeline record GUID shown by `tiger azdo jobs`.
When both filters are supplied, both must match.

Each check discovers matching jobs from the current live timeline. If none have
appeared yet, waiting continues until they appear or the build completes; no
matches in a completed build is an error. With `--job-name`, Azure DevOps only adds
Job records once their stage/phase starts, so waiting also continues while any
stage or phase is unfinished and has no jobs yet (it could still produce a match).
Unrelated jobs that are already running do not block completion. `--job-id` alone
returns as soon as that job completes.

JSON progress snapshots on stderr list matched job IDs, names, states, and results,
plus `pendingJobSources` (unexpanded stages/phases still being waited on), when they
change (including the initial list). Stdout contains one final JSON
object with `build` and `jobs` (an empty list in whole-run mode). Completion returns
exit code 0 regardless of result, including failed, canceled, or skipped jobs;
inspect the JSON result to distinguish outcomes. Errors, timeout, and cancellation
return a nonzero exit code. Checks default to every 10 seconds, with no timeout.
Both modes accept `--org` and `--project`.

## Retrying Azure DevOps pipelines

```
tiger azdo retry 12345 --org dnceng-public --project public
tiger azdo retry 12345 --failed-only --org dnceng-public --project public
tiger azdo retry --pr 42 --repo dotnet/roslyn --org dnceng-public --project public
tiger azdo retry --pr 42 --repo dotnet/roslyn --org dnceng-public --failed-only
```

The default queues a full rerun with a new build ID using the original pipeline,
branch, commit, and parameters. `--failed-only` retries failed jobs in the existing
run without rerunning successful jobs, subject to Azure DevOps eligibility and
dependency rules. Both commands return the resulting build as JSON and require
permission to queue/retry builds. An unsupported failed-job retry fails; it does
not fall back to a full rerun.
Full retries can also be rejected by Azure DevOps queue-time variable policies,
including restrictions on copying PR system variables from the original build.
The command reports the server's error details without bypassing these policies.

Use either a build ID or `--pr` with `--repo owner/repo`, not both. PR mode queries
live Azure DevOps and targets the single most recently queued build for that PR
in the selected organization/project, across all pipelines and regardless of
status or result. If no build matches, the command fails without retrying anything.
Both forms accept `--org` and `--project` (defaults: `dnceng-public` and `public`).