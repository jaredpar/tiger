# Tiger

Tiger manages CI/CD investigations through an interactive console, a local web command center and structured CLI commands. It polls Azure DevOps pipelines, caches build/test results in SQLite, analyzes failures and produces health reports.

See `docs/architecture.md` for full design details and `docs/todo.md` for the work plan.

## Prerequisites

Install the .NET 10 SDK and Git to build and run from this repository.

1. Be connected to the VPN.
2. This tool uses Azure Identity for authentication — use `az login` to authenticate. You can also use `az account set -s <subscription name>` to set the subscription.

## Building

```
dotnet build Tiger.slnx
```

## Running

Use the launcher in the repository root as the primary local entry point.
Every invocation fetches from GitHub (`origin`), fast-forwards the current branch
to `origin/main`, builds Tiger, and runs it with all supplied arguments.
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

Omit arguments to open the interactive dashboard. Both launchers resolve the
repository from their own location and return Tiger's exit code.

To run directly without automatically updating from GitHub:

```
dotnet run --project src/Tiger
```

### Headless serve

`tiger serve` runs the background services without the interactive dashboard and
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

The same seven background services run in the console and web modes. Closing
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

Configuration shows the actual config path, read-only poll interval/window and
editable sources, repositories and GitHub/TfsGit repository types. Every saved
change requests a full-window backfill; active worker passes can finish with the
old snapshot, and subsequent passes use the new sources (known issues refresh
every 15 minutes). An empty repository list means **all repositories**, including
after removal of the last entry. Removals require confirmation. Stale tabs and
external config edits are rejected rather than overwritten; restart after
editing `config.json` outside the web interface. Removed sources' cached data
remains until retention.

```
tiger serve
tiger serve --port 5200
```

This is a **local, single-user interface using the server process's credentials**,
not a remotely authenticated service. Do not expose it through a proxy/tunnel.
Requests require a `Host` of `127.0.0.1:<port>` or `localhost:<port>`; mutations
also require same-origin requests and antiforgery tokens. No credentials are
edited or returned by the web UI. The console remains supported: stop `serve`
before running `tiger` against the same directory. `tiger azdo` and `tiger helix`
retain their structured JSON interfaces; retry/download/database-deletion
commands are not new web actions.

Unlike the dashboard, `serve` does not prompt: an invalid `config.json` or an
outdated database schema makes it exit with code 1 and leaves all data in place.
Fix invalid JSON at the printed path. Rebuilding an outdated database through
interactive `tiger` is destructive and requires confirmation; back up data first.

### Web troubleshooting

| Symptom | Action |
|---|---|
| Port already in use | Stop the intended listener or choose `--port`; Tiger never silently chooses another port. |
| Another Tiger process owns the data directory | Stop that dashboard/serve/poller normally, or use a separate `TIGER_HOME`. The lock, not a leftover owner JSON file, is authoritative. |
| Tool, authentication or permission error | Install/sign in to `gh` for GitHub workflows; verify Azure credentials and required access for ingestion. Read the page error and Status. An error is not an empty successful result. |
| Missing build/report/transcript/files | Refresh the originating page. Retention or external cleanup can remove cached data and files behind an open tab; Tiger cannot reconstruct a missing file from its link. |
| Queued/running work seems unchanged | Reload its result page; only Status polls. A previous report stays visible during health evaluation. |
| Status says disconnected | Check that `tiger serve` is still running at the same port. Status retries every five seconds and identifies a restarted process; other pages need reload. |
| Configuration conflict | Review the current values before resubmitting. For external file edits, restart to load them first. Invalid drafts are retained and nothing is saved. |

### Data directory and ownership

Tiger keeps its configuration, database and artifacts in `~/.tiger`. Set the
`TIGER_HOME` environment variable to use a different directory for every command
(it is created if missing).

Only one process may run the background services for a data directory. The
dashboard, `tiger serve` and `tiger poll start` hold an exclusive lock on
`tiger.lock` in the data directory and describe themselves in `tiger.owner.json`.
A second owner exits with an error naming the running process. Query commands
(`azdo`, `helix`, `status`, `config`, `db`, `health`) do not take the lock.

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