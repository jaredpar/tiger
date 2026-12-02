# Copilot Instructions

This is the **Tiger** project — a CLI tool for managing CI/CD infrastructure.

## Workflow

Work through `docs/todo.md` **one item at a time**:
1. Implement the change for the current item
2. **Stop and present the changes for human review** — do NOT commit or move on
3. Only after explicit approval: commit and proceed to the next item

Rules:

- Do not commit without explicit approval.
- Do not delete `tiger.db` without explicit approval.

## Key Documentation

Read `docs/architecture.md` for full context on:
- Project structure and naming conventions
- Separate live CLI and web dashboard with a minimal shared core
- SQLite schema design (multi-org aware)
- Configuration format
- Authentication approach
- Technology stack

Read `docs/todo.md` for the current work item checklist.

## Keeping SKILL.md Files in Sync

When changing the SQLite database schema (adding/removing/renaming tables or columns) or
adding/changing valid values for existing columns (e.g. new status values), you **must**
update the corresponding `SKILL.md` files under `src/Tiger/skills/` to stay in sync.
The `tiger-data/SKILL.md` file documents the full schema and is used by MCP skills to
query the database correctly.

When adding, removing, or renaming `tiger azdo` or `tiger helix` CLI subcommands, you
**must** update `src/Tiger/skills/tiger-cli/SKILL.md` to keep the command tables in sync.
This skill file is how MCP agents discover available CLI commands for querying live
AzDO and Helix data.

## CLI Subcommand Conventions

- The `tiger azdo` and `tiger helix` subcommands are designed for **agent consumption**, not human use. They must produce **structured JSON output** (via `JsonSerializer.Serialize` with `JsonOptions.Indented`). Do not use Spectre.Console tables, color markup, or interactive prompts in these commands.
- The web dashboard is the separate `dashboard` application. Its only subcommand is `reset`; all other interaction belongs in web pages. There is no terminal dashboard.

## Conventions

- Projects/namespaces use PascalCase: `Tiger`, `Tiger.Core`
- User-facing artifacts use lowercase: `tiger.exe`, `~/.tiger/`
- Target framework: `net10.0`
- Build-scoped SQLite data uses `(organization, build_id)`; polling watermarks use `(organization, project)`
- GitHub operations use the user's `gh` CLI auth
- AzDO auth uses `DefaultAzureCredential`

## Testing

When modifying code that has associated tests (check `src/Tiger.Tests/`), you **must**
update or add tests to cover your changes. Run `dotnet test --nologo` to verify all tests
pass before presenting changes for review.

### Assertion Style — All Tests

Do **not** use `Assert.Contains` to spot-check fragments of output. Every test must assert
against the **complete expected value** using `Assert.Equal` with a raw string literal so the
full behavior is visible and regressions are caught precisely.

- For single-value results: `Assert.Equal("expected value", actual);`
- For multi-line output: use a raw string literal (`"""..."""`) as the expected value and
  `Assert.Equal(expected, actual)` (with `ignoreLineEndingDifferences: true` if needed).
- For list results: join lines and compare the full string, or assert each element by index.
  Never use `Assert.Contains(collection, predicate)` to search for a matching element.

This applies to **all** test classes — not just UI rendering tests.

### Web UI Tests

Web rendering tests use TestServer/HtmlRenderer and compare complete expected HTML.
Keep existing request-protection, operation-lifetime and exact-output tests intact.
Do not reintroduce terminal rendering, panel navigation or Spectre menu tests.

## Application Boundaries

- `src/Tiger`: live AzDO/Helix CLI only; references `Tiger.Core`, not dashboard or SQLite.
- `src/Tiger.Core`: shared live clients, API models, authentication and JSON helpers.
- `src/Tiger.Dashboard`: web UI, SQLite, configuration, background services, GitHub integrations and reset.
- Dashboard defaults to serving the web UI. `dashboard reset` deletes only the database
  and SQLite sidecars under the exclusive data-directory lock. Preserve config/reports/logs.
- Startup/help/reset must never prompt. Help/reset must work despite invalid configuration
  or an outdated schema. Normal startup never automatically deletes data.
- Root `tiger.cmd/sh` and `dashboard.cmd/sh` update, build and run their respective apps.
- Agent skills have one source under `src/Tiger/skills` and invoke `tiger` by name. The dashboard
  references the CLI project so `tiger` is deployed side by side and on PATH for its agents.

### Code Style

- **if/try/catch** bodies and braces must be on separate lines — never on the same line as the keyword.
- **Escape** always means "go back" or "cancel" in any interactive context.
- **Regular expressions** must use `[GeneratedRegex]` source generators instead of `new Regex(...)` or
  `Regex.Match(...)`. This provides compile-time validation, better performance, and avoids runtime
  compilation. The containing class must be `partial` to support the generated code.
- **Branch names** displayed in the UI must be simplified using `Investigation.SimplifyBranch()` to strip
  `refs/heads/` and `refs/pull/` prefixes (e.g. `refs/heads/main` → `main`).
