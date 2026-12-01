# Tiger

Tiger is a CLI tool for managing CI/CD infrastructure. It polls Azure DevOps pipelines for completed builds, stores results in a local SQLite database, detects flaky tests, and serves MCP tools for a copilot console experience.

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

Opening `http://127.0.0.1:5199/` in a browser shows the web command center shell.
It has navigation to the seven areas (Builds, Tests, Health, Analysis, Agents,
Configuration, Status). Builds, test failures, analysis, health reports and live Status are available;
unfinished areas and actions are explicitly labeled. Stop `tiger serve` and
run `tiger` to use the remaining console dashboard features. Closing the browser
tab does not stop the background services. Requests are only accepted with a
`Host` of `127.0.0.1:<port>` or `localhost:<port>`.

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

```
tiger serve
tiger serve --port 5200
```

Unlike the dashboard, `serve` does not prompt: an invalid `config.json` or an
outdated database schema makes it exit with code 1 and leaves all data in place.
Run `tiger` interactively to rebuild an outdated database.

### Data directory and ownership

Tiger keeps its configuration, database and artifacts in `~/.tiger`. Set the
`TIGER_HOME` environment variable to use a different directory for every command
(it is created if missing).

Only one process may run the background services for a data directory. The
dashboard, `tiger serve` and `tiger poll start` hold an exclusive lock on
`tiger.lock` in the data directory and describe themselves in `tiger.owner.json`.
A second owner exits with an error naming the running process. Query commands
(`azdo`, `helix`, `status`, `config`, `db`, `health`) do not take the lock.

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