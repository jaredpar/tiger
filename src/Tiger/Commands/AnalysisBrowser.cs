using Spectre.Console;

namespace Tiger.Commands;

/// <summary>
/// Browser for viewing build analysis results. Shows recent analyses,
/// detail views with full diagnosis, and supports re-running analysis.
/// </summary>
public sealed partial class AnalysisBrowser
{
    private readonly PanelRenderer _ui = PanelRenderer.Create();

    private readonly TigerDatabase _db;
    private readonly BuildAnalysisService? _analysisService;
    private readonly AzdoClientFactory _clientFactory;
    private readonly string _configDirectory;

    public AnalysisBrowser(TigerDatabase db, BuildAnalysisService? analysisService, AzdoClientFactory clientFactory, string configDirectory)
    {
        _db = db;
        _analysisService = analysisService;
        _clientFactory = clientFactory;
        _configDirectory = configDirectory;
    }

    public void Browse()
    {
        while (true)
        {
            var analyses = _db.GetRecentAnalyses(50);
            if (analyses.Count == 0)
            {
                _ui.RenderDetailPanel(
                    ["Analysis"],
                    null,
                    ["[dim]No analyses yet. Failed builds will be analyzed automatically.[/]"],
                    "[blue]Esc[/] Back");
                Console.ReadKey(true);
                return;
            }

            var items = analyses.Select(a =>
            {
                var statusIcon = a.Status switch
                {
                    "complete" => "[green]+[/]",
                    "running" => "[yellow]~[/]",
                    "pending" => "[dim]...[/]",
                    "skipped" => "[blue]-[/]",
                    "failed" => "[red]X[/]",
                    _ => "[dim]?[/]",
                };
                var category = a.Category is not null ? $"[dim]({Markup.Escape(a.Category)})[/]" : "";
                var label = $"{statusIcon} {Markup.Escape(a.DefinitionName)} #{a.BuildId} {category}";

                if (AnalysisQueries.GetPreview(a.DiagnosisSummary) is { } preview)
                {
                    label += $" [dim]— {Markup.Escape(preview)}[/]";
                }

                return label;
            }).ToList();

            var commands = new List<CommandBarItem>();

            var selected = _ui.SelectInPanel(
                ["Analysis"],
                $"[dim]{analyses.Count} analysis result(s)[/]",
                items,
                commands);
            if (selected < 0)
            {
                return;
            }

            ShowAnalysisDetail(analyses[selected]);
        }
    }

    /// <summary>
    /// Shows the detail view for a single analysis, with re-run, log view, and build navigation.
    /// </summary>
    public void ShowAnalysisDetail(BuildAnalysisInfo analysis)
    {
        while (true)
        {
            var commands = BuildDetailCommands(_analysisService is not null);

            _ui.TruncationEnabled = false;
            var detailLines = new List<string>
            {
                PanelRenderer.FormatField("Status", FormatStatus(analysis.Status)),
                PanelRenderer.FormatField("Organization", Markup.Escape(analysis.Organization)),
                PanelRenderer.FormatField("Project", Markup.Escape(analysis.Project)),
                PanelRenderer.FormatField("Build", Markup.Escape(analysis.BuildNumber)),
                PanelRenderer.FormatField("Branch", Markup.Escape(BrowserUI.SimplifyBranch(analysis.SourceBranch))),
            };
            if (analysis.Category is not null)
            {
                detailLines.Add(PanelRenderer.FormatField("Category", Markup.Escape(analysis.Category)));
            }
            if (analysis.Confidence is not null)
            {
                detailLines.Add(PanelRenderer.FormatField("Confidence", Markup.Escape(analysis.Confidence)));
            }
            detailLines.Add(PanelRenderer.FormatField("Created", Markup.Escape(analysis.CreatedAt)));
            if (analysis.CompletedAt is not null)
            {
                detailLines.Add(PanelRenderer.FormatField("Completed", Markup.Escape(analysis.CompletedAt)));
            }
            if (analysis.LogPath is not null && File.Exists(analysis.LogPath))
            {
                detailLines.Add(PanelRenderer.FormatField("Full log", BrowserUI.FormatLink($"file://{analysis.LogPath}", Path.GetFileName(analysis.LogPath))));
            }
            detailLines.Add("");

            if (analysis.DiagnosisSummary is not null)
            {
                if (analysis.Category == "known-issue")
                {
                    detailLines.Add(PanelRenderer.FormatSectionTitle("Known Issues"));
                    foreach (var line in AnalysisQueries.ParseKnownIssues(_db, analysis.DiagnosisSummary))
                    {
                        detailLines.Add(line.Url is not null && line.Label is not null
                            ? $"  {BrowserUI.FormatLink(line.Url, line.Label)} {Markup.Escape(line.Text)}"
                            : $"  {Markup.Escape(line.Text)}");
                    }
                }
                else
                {
                    detailLines.AddRange(BuildDiagnosisLines(analysis, _ui.ContentWidth));
                }
            }
            _ui.RenderDetailPanel(
                ["Analysis", $"{Markup.Escape(analysis.DefinitionName)} #{analysis.BuildId}"],
                $"{FormatStatus(analysis.Status)}  {Markup.Escape(analysis.Project)}",
                detailLines,
                PanelRenderer.BuildCommandBarString(commands));

            while (true)
            {
                var key = Console.ReadKey(true);
                if (_ui.HandleDetailScroll(key))
                {
                    continue;
                }

                if (key.Key == ConsoleKey.Escape)
                {
                    return;
                }

                if (key.Key == ConsoleKey.R && _analysisService is not null)
                {
                    _analysisService.RequestAnalysis(analysis.Organization, analysis.BuildId);
                    analysis = CreateQueuedAnalysis(analysis);
                    break; // re-render with queued state
                }

                if (key.Key == ConsoleKey.F && _analysisService is not null)
                {
                    _analysisService.RequestAnalysis(analysis.Organization, analysis.BuildId, fullAnalysisCheck: true);
                    analysis = CreateQueuedAnalysis(analysis);
                    break; // re-render with queued state
                }

                if (key.Key == ConsoleKey.V)
                {
                    ShowFullLog(analysis);
                    break; // re-render
                }

                if (key.Key == ConsoleKey.B)
                {
                    var buildBrowser = new BuildBrowser(_db, _clientFactory, _configDirectory, _analysisService);
                    buildBrowser.BrowseBuild(analysis.Organization, analysis.Project, analysis.BuildId);
                    break; // re-render
                }

                if (key.Key == ConsoleKey.A)
                {
                    var repository = BrowserUI.GetBuildRepository(_db, analysis.Organization, analysis.BuildId);
                    AgentTaskPage.Show(_db, repository, $"{analysis.DefinitionName} #{analysis.BuildId}",
                        $"Build Analysis: {analysis.DefinitionName} #{analysis.BuildId}",
                        BuildAgentContext(analysis));
                    break;
                }
            }
        }
    }

    internal static List<CommandBarItem> BuildDetailCommands(bool canAnalyze)
    {
        var commands = new List<CommandBarItem>();
        if (canAnalyze)
        {
            commands.Add(new("Re-run", ConsoleKey.R, 1));
            commands.Add(new("Force full", ConsoleKey.F, 2));
        }
        commands.Add(new("View log", ConsoleKey.V, 3));
        commands.Add(new("Build detail", ConsoleKey.B, 4));
        commands.Add(new("Agent Task", ConsoleKey.A, 5));
        return commands;
    }

    internal static string BuildAgentContext(BuildAnalysisInfo analysis)
    {
        var context = new System.Text.StringBuilder();
        context.AppendLine(analysis.Category == "known-issue" ? "## Known Issues" : "## Diagnosis");
        context.AppendLine();
        if (GetDiagnosisSummary(analysis) is { } diagnosis)
        {
            context.AppendLine(diagnosis);
        }
        return context.ToString();
    }

    internal static List<string> BuildDiagnosisLines(BuildAnalysisInfo analysis, int contentWidth) =>
        [PanelRenderer.FormatSectionTitle("Diagnosis"),
         .. MarkdownRenderer.ToMarkupLines(GetDiagnosisSummary(analysis) ?? "", contentWidth)];

    internal static string? GetDiagnosisSummary(BuildAnalysisInfo analysis) => AnalysisQueries.GetDiagnosisSummary(analysis);

    private void ShowFullLog(BuildAnalysisInfo analysis)
    {
        _ui.TruncationEnabled = false;
        List<string> detailLines;
        var log = AnalysisQueries.ReadLog(analysis.LogPath, AnalysisQueries.LogDisplayLimit);
        if (log.State != AnalysisLogState.Available)
        {
            detailLines = ["[dim]No log file available.[/]"];
        }
        else
        {
            var content = log.IsTruncated ? log.Content + "\n\n... (truncated — see full file on disk)" : log.Content;
            detailLines = MarkdownRenderer.ToMarkupLines(content, _ui.ContentWidth);
        }
        _ui.RenderDetailPanel(
            ["Analysis", $"#{analysis.BuildId}", "Log"],
            $"[dim]{Markup.Escape(analysis.DefinitionName)}[/]",
            detailLines,
            "[blue]Esc[/] Back");

        while (true)
        {
            var key = Console.ReadKey(true);
            if (_ui.HandleDetailScroll(key))
            {
                continue;
            }
            if (key.Key == ConsoleKey.Escape)
            {
                return;
            }
        }
    }

    private static string FormatStatus(string status) => status switch
    {
        "complete" => "[green]Complete[/]",
        "running" => "[yellow]Running[/]",
        "queued" => "[yellow]Queued[/]",
        "pending" => "[dim]Pending[/]",
        "skipped" => "[blue]Skipped[/]",
        "failed" => "[red]Failed[/]",
        _ => Markup.Escape(status),
    };

    private static BuildAnalysisInfo CreateQueuedAnalysis(BuildAnalysisInfo original) => new()
    {
        Organization = original.Organization,
        BuildId = original.BuildId,
        Status = "queued",
        Project = original.Project,
        DefinitionName = original.DefinitionName,
        BuildNumber = original.BuildNumber,
        SourceBranch = original.SourceBranch,
        CreatedAt = original.CreatedAt,
    };
}
