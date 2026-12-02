using Spectre.Console;

namespace Tiger.Commands;

/// <summary>
/// Browsable, filterable view of test failures across builds.
/// Uses BrowserUI for shared components and BuildBrowser for build drill-down.
/// </summary>
public sealed class TestBrowser
{
    private readonly PanelRenderer _ui = PanelRenderer.Create();

    private readonly TigerDatabase _db;
    private readonly AzdoClientFactory _clientFactory;
    private readonly string _configDirectory;
    private readonly TestFilter _filter;

    public TestBrowser(TigerDatabase db, AzdoClientFactory clientFactory, string configDirectory)
    {
        _db = db;
        _clientFactory = clientFactory;
        _configDirectory = configDirectory;
        _filter = TestFilter.Load(configDirectory);
    }

    private void SaveFilter() => _filter.Save(_configDirectory);

    public void Browse()
    {
        while (true)
        {
            var tests = QueryTests();

            var filterText = _filter.IsActive
                ? $"Filter: {Markup.Escape(_filter.ToString())}"
                : "[dim]Filter: (none)[/]";
            var context = tests.Count > 0
                ? $"{filterText}  [dim]({tests.Count} failed test(s))[/]"
                : filterText;

            if (tests.Count == 0)
            {
                var emptyMsg = _filter.IsActive
                    ? "[yellow]No test failures match the current filter.[/]"
                    : "[yellow]No test failures recorded yet.[/]";

                _ui.RenderDetailPanel(
                    ["Tests"],
                    context,
                    [emptyMsg],
                    PanelRenderer.BuildCommandBarString(new List<CommandBarItem>
                    {
                        new("Edit filter", ConsoleKey.E, -5),
                        new("Filter menu", ConsoleKey.F, -2),
                    }));

                var emptyKey = Console.ReadKey(true);
                if (emptyKey.Key == ConsoleKey.E) { EditFilter(); continue; }
                if (emptyKey.Key == ConsoleKey.F) { ShowFilterMenu(); continue; }
                if (emptyKey.Key == ConsoleKey.H) { ShowFilterHelp(); continue; }
                if (emptyKey.Key == ConsoleKey.C) { _filter.Clear(); SaveFilter(); continue; }
                return;
            }

            var choices = tests.Select(t =>
            {
                var title = t.TestName.Length > 70 ? t.TestName[..67] + "..." : t.TestName;
                return $"[red]X[/] {Markup.Escape(title)}  [dim]({t.FailCount} build(s))[/]";
            }).ToList();

            var commands = new List<CommandBarItem>
            {
                new("Edit filter", ConsoleKey.E, -5),
                new("Filter menu", ConsoleKey.F, -2),
                new("Help", ConsoleKey.H, -3),
            };
            if (_filter.IsActive)
            {
                commands.Add(new("Clear", ConsoleKey.C, -4));
            }

            var selected = _ui.SelectInPanel(
                ["Tests"],
                context,
                choices,
                commands);

            if (selected == -5) { EditFilter(); continue; }
            if (selected == -2) { ShowFilterMenu(); continue; }
            if (selected == -3) { ShowFilterHelp(); continue; }
            if (selected == -4) { _filter.Clear(); SaveFilter(); continue; }
            if (selected < 0) return;

            var test = tests[selected];
            ShowTestDetail(test);
        }
    }

    private void ShowTestDetail(TestRow test)
    {
        var truncate = true;
        while (true)
        {
            var info = BrowserUI.LoadTestDetail(_db, null, null, test.TestName);
            if (info is null)
            {
                _ui.RenderDetailPanel(
                    ["Tests", "Detail"],
                    null,
                    ["[yellow]No test failure data found.[/]"],
                    "[blue]Esc[/] Back");
                Console.ReadKey(true);
                return;
            }

            _ui.TruncationEnabled = truncate;
            var shortTitle = test.TestName.Length > 60 ? test.TestName[..57] + "..." : test.TestName;
            var commands = new List<CommandBarItem>
            {
                new("Builds with failure", ConsoleKey.B, -2),
                new("Agent task", ConsoleKey.A, -3),
                new(truncate ? "Truncate: off" : "Truncate: on", ConsoleKey.T, -5),
            };
            if (info.HelixJobName is not null)
            {
                commands.Add(new("Helix", ConsoleKey.H, -4));
            }

            _ui.RenderDetailPanel(
                ["Tests", Markup.Escape(shortTitle)],
                null,
                BrowserUI.BuildTestDetailLines(info),
                PanelRenderer.BuildCommandBarString(commands));

            while (true)
            {
                var key = Console.ReadKey(true);
                if (_ui.HandleDetailScroll(key)) continue;
                if (key.Key == ConsoleKey.Escape)
                {
                    _ui.TruncationEnabled = true;
                    return;
                }
                if (key.Key == ConsoleKey.T)
                {
                    truncate = !truncate;
                    break; // re-render with updated truncate
                }
                if (key.Key == ConsoleKey.B)
                {
                    _ui.TruncationEnabled = true;
                    ShowTestBuilds(test);
                    break; // re-render detail after returning
                }
                if (key.Key == ConsoleKey.A)
                {
                    _ui.TruncationEnabled = true;
                    BrowserUI.CreateAgentTask(_db, info);
                    break; // re-render detail after returning
                }
                if (key.Key == ConsoleKey.H && info.HelixJobName is not null)
                {
                    _ui.TruncationEnabled = true;
                    ShowHelixWorkItemDetail(info);
                    break; // re-render detail after returning
                }
            }
        }
    }

    private void ShowHelixWorkItemDetail(BrowserUI.TestDetailInfo info)
    {
        var detailLines = new List<string>();
        if (info.IsHelixDeadletter)
        {
            detailLines.Add("[bold red on yellow] !! HELIX DEAD LETTER — Infrastructure failure [/]");
            detailLines.Add("");
        }
        detailLines.Add(PanelRenderer.FormatField("Job", Markup.Escape(info.HelixJobName!)));
        if (info.HelixWorkItemName is not null)
        {
            detailLines.Add(PanelRenderer.FormatField("Work Item", Markup.Escape(info.HelixWorkItemName)));
            var url = HelixClient.GetConsoleUrl(info.HelixJobName!, info.HelixWorkItemName);
            detailLines.Add(PanelRenderer.FormatField("Console", BrowserUI.FormatLink(url, "Console Log")));
        }
        if (info.HelixFiles is { Count: > 0 })
        {
            detailLines.Add("");
            detailLines.Add(PanelRenderer.FormatSectionTitle($"Files ({info.HelixFiles.Count})"));
            foreach (var (name, uri) in info.HelixFiles)
            {
                detailLines.Add(uri is not null
                    ? $"  {BrowserUI.FormatLink(uri, name)}"
                    : $"  {Markup.Escape(name)}");
            }
        }
        _ui.RenderDetailPanel(
            ["Tests", "Helix Work Item"],
            null,
            detailLines,
            "[blue]Esc[/] Back");
        while (true)
        {
            var key = Console.ReadKey(true);
            if (_ui.HandleDetailScroll(key)) continue;
            if (key.Key == ConsoleKey.Escape) return;
        }
    }

    private void ShowTestBuilds(TestRow test)
    {
        var shortTitle = test.TestName.Length > 60 ? test.TestName[..57] + "..." : test.TestName;
        var builds = TestQueries.RelatedBuilds(_db, test.TestName);

        if (builds.Count == 0)
        {
            _ui.RenderDetailPanel(
                ["Tests", Markup.Escape(shortTitle), "Builds"],
                null,
                ["[yellow]No builds found.[/]"],
                "[blue]Esc[/] Back");
            Console.ReadKey(true);
            return;
        }

        var choices = builds.Select(b =>
            BrowserUI.FormatBuildChoice(b.BuildId, b.DefinitionName, b.Result,
                b.FinishTime, b.PrNumber)).ToList();

        var commands = new List<CommandBarItem>();
        var selected = _ui.SelectInPanel(
            ["Tests", Markup.Escape(shortTitle), "Builds"],
            $"[dim]{builds.Count} build(s) with this failure[/]",
            choices,
            commands);

        if (selected >= 0)
        {
            var b = builds[selected];
            // Navigate into the full BuildBrowser for this build
            var browser = new BuildBrowser(_db, _clientFactory, _configDirectory);
            browser.BrowseBuild(b.Organization, b.Project, b.BuildId);
        }
    }

    // ── Queries ──────────────────────────────────────────────────────

    private List<TestRow> QueryTests()
    {
        return TestQueries.List(_db, _filter)
            .Select(test => new TestRow(test.TestName, test.BuildCount)).ToList();
    }

    // ── Filter UI ────────────────────────────────────────────────────

    private void EditFilter()
    {
        var currentValue = _filter.IsActive ? _filter.ToString() : null;
        var result = _ui.PromptInPanel(
            ["Tests", "Edit Filter"],
            "Enter filter expression (e.g. test:Foo,!Bar,!Baz repo:roslyn def:*-CI)",
            currentValue);

        if (result is not null)
        {
            _filter.ParseExpression(result);
            SaveFilter();
        }
    }

    private void ShowFilterMenu()
    {
        while (true)
        {
            var commands = new List<CommandBarItem>
            {
                new("Name", ConsoleKey.N, 1),
                new("Repository", ConsoleKey.R, 2),
                new("Definition", ConsoleKey.D, 3),
                new("Kind", ConsoleKey.K, 4),
                new("PR number", ConsoleKey.P, 5),
                new(_filter.ShowHelixWorkItems ? "Helix: hide" : "Helix: show", ConsoleKey.X, 7),
                new("Clear", ConsoleKey.C, 6),
            };

            _ui.RenderDetailPanel(
                ["Tests", "Filter"],
                null,
                new List<string>
                {
                    "Filter test failures by name, repository, definition, kind, etc.",
                    "",
                    _filter.IsActive
                        ? $"[bold]Current filter:[/] {Markup.Escape(_filter.ToString())}"
                        : "[dim]No filter active[/]",
                    "",
                    "[dim]Syntax: substring match by default, * for wildcards, ! suffix for exact[/]",
                },
                PanelRenderer.BuildCommandBarString(commands));

            var key = Console.ReadKey(true);
            switch (key.Key)
            {
                case ConsoleKey.N:
                    _filter.TestNamePattern = _ui.PromptInPanel(["Tests", "Filter"], "Test name pattern (e.g. Serialization, !Flaky, Foo,!Bar,!Baz)");
                    SaveFilter();
                    continue;
                case ConsoleKey.R:
                    _filter.RepoPattern = _ui.PromptInPanel(["Tests", "Filter"], "Repository pattern (e.g. roslyn, dotnet/*)");
                    SaveFilter();
                    continue;
                case ConsoleKey.D:
                    _filter.DefinitionPattern = _ui.PromptInPanel(["Tests", "Filter"], "Definition pattern (e.g. ci, roslyn-CI*)");
                    SaveFilter();
                    continue;
                case ConsoleKey.K:
                    _filter.KindPattern = BrowserUI.PromptKindFilter(_ui);
                    SaveFilter();
                    continue;
                case ConsoleKey.P:
                    _filter.PrNumber = PromptPrNumber();
                    SaveFilter();
                    continue;
                case ConsoleKey.C:
                    _filter.Clear();
                    SaveFilter();
                    continue;
                case ConsoleKey.X:
                    _filter.ShowHelixWorkItems = !_filter.ShowHelixWorkItems;
                    SaveFilter();
                    continue;
                case ConsoleKey.Escape:
                    return;
                default:
                    continue;
            }
        }
    }

    /// <summary>
    /// Prompts the user to enter a PR number. Returns null if cancelled or invalid.
    /// </summary>
    private int? PromptPrNumber()
    {
        var raw = _ui.PromptInPanel(["Tests", "Filter"], "PR number (e.g. 12345)");
        if (raw is null)
        {
            return null;
        }
        return int.TryParse(raw, out var pr) ? pr : null;
    }

    private void ShowFilterHelp()
    {
        _ui.RenderDetailPanel(
            ["Tests", "Filter Help"],
            null,
            new List<string>
            {
                "[bold]Quick filter (E):[/]",
                "  Type an expression like: [blue]test:Serialization repo:roslyn[/]",
                "",
                "[bold]Matching (default: contains / LIKE):[/]",
                "  [dim]Serial - matches tests containing 'Serial'[/]",
                "  [dim]*EditAndContinue* - matches tests with 'EditAndContinue'[/]",
                "",
                "[bold]Exact match (append !):[/]",
                "  [dim]dotnet/roslyn! - matches exactly 'dotnet/roslyn'[/]",
                "",
                "[bold]Exclude test names (test: only, prefix with !):[/]",
                "  [dim]test:!Serialization - excludes tests containing 'Serialization'[/]",
                "  [dim]test:Foo,!Bar,!Baz - matches 'Foo' but excludes 'Bar' and 'Baz'[/]",
                "",
                "[bold]Filter prefixes:[/]",
                "  [blue]test:[/]  Test name",
                "  [blue]repo:[/]  Repository name",
                "  [blue]def:[/]   Definition/pipeline name",
                "  [blue]kind:[/]  Build kind (pr, ci)",
                "  [blue]pr:[/]    PR number",
                "  [blue]helix:[/] Show helix work items (on/off, default: off)",
                "",
                "[bold]Multiple filters combine with AND.[/]",
            },
            "[blue]Esc[/] Back");
        Console.ReadKey(true);
    }

    // ── Types ────────────────────────────────────────────────────────

    private record TestRow(string TestName, int FailCount);
}
