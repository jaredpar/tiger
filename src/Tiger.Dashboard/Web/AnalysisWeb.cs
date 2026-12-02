using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Tiger.Dashboard.Web.Components;

namespace Tiger.Dashboard.Web;

/// <summary>
/// The Analysis area (BLD-7, ANL-1..4): the recent analyses list, the shared analysis detail,
/// the controlled transcript viewer and the confirmed queue actions. Queued work runs on the
/// runtime's <see cref="BuildAnalysisService"/> and is tracked by <see cref="AnalysisOperations"/>.
/// </summary>
internal static class AnalysisWeb
{
    public const string ListPath = "/analysis";
    public const int ListLimit = 50;
    public const string ResultParameter = "result";
    public const string ResultQueued = "queued";
    public const string ResultInProgress = "in-progress";

    private static readonly string[] ReadMethods = [HttpMethods.Get, HttpMethods.Head];

    public static void MapAnalysis(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods(ListPath, ReadMethods, (TigerRuntimeHostedService host, AnalysisOperations operations) =>
        {
            if (host.Runtime is not { } runtime)
            {
                return Page<AnalysisPage>(StatusCodes.Status503ServiceUnavailable, new() { [nameof(AnalysisPage.Model)] = null });
            }

            var rows = runtime.Database.GetRecentAnalyses(ListLimit)
                .Select(analysis => new AnalysisRow(analysis, operations.GetProgress(runtime, analysis.Organization, analysis.BuildId, analysis),
                    AnalysisQueries.GetPreview(analysis.DiagnosisSummary)))
                .ToList();
            return Page<AnalysisPage>(StatusCodes.Status200OK, new()
            {
                [nameof(AnalysisPage.Model)] = new AnalysisListModel(rows, runtime.ServiceLog.LocalTimeZone),
            });
        });

        const string detailRoute = ListPath + "/{organization}/{project}/{buildId:int}";
        endpoints.MapMethods(detailRoute, ReadMethods,
            (string organization, string project, int buildId, HttpContext context, TigerRuntimeHostedService host, AnalysisOperations operations) =>
            {
                var navigation = NavigationContext.Parse(context.Request.Query[NavigationContext.FromParameter]);
                var (status, model) = Load(host.Runtime, operations, organization, project, buildId, navigation, standalone: true);
                return Page<AnalysisDetailPage>(status, new()
                {
                    [nameof(AnalysisDetailPage.Identity)] = new BuildIdentity(organization, project, buildId),
                    [nameof(AnalysisDetailPage.Context)] = navigation,
                    [nameof(AnalysisDetailPage.Ready)] = host.Runtime is not null,
                    [nameof(AnalysisDetailPage.Model)] = model,
                    [nameof(AnalysisDetailPage.Result)] = context.Request.Query[ResultParameter].ToString() switch
                    {
                        ResultQueued => ResultQueued,
                        ResultInProgress => ResultInProgress,
                        _ => null,
                    },
                });
            });

        endpoints.MapMethods(detailRoute + "/log", ReadMethods,
            (string organization, string project, int buildId, HttpContext context, TigerRuntimeHostedService host) =>
                Log(host.Runtime, context, organization, project, buildId));

        endpoints.MapMethods(detailRoute + "/queue", ReadMethods,
            (string organization, string project, int buildId, HttpContext context, TigerRuntimeHostedService host, AnalysisOperations operations, IAntiforgery antiforgery) =>
                Confirm(host.Runtime, operations, antiforgery, context, organization, project, buildId, context.Request.Query["mode"].ToString(),
                    NavigationContext.Parse(context.Request.Query[NavigationContext.FromParameter])));

        endpoints.MapPost(detailRoute + "/queue",
            async (string organization, string project, int buildId, HttpContext context, TigerRuntimeHostedService host, AnalysisOperations operations, IAntiforgery antiforgery) =>
            {
                var form = await context.Request.ReadFormAsync();
                var mode = form["mode"].ToString();
                var navigation = NavigationContext.Parse(form[NavigationContext.FromParameter]);
                var full = ParseMode(mode);
                if (host.Runtime is not { } runtime || full is null || AnalysisOperations.UnavailableReason(runtime) is not null
                    || BuildQueries.GetBuild(runtime.Database, organization, project, buildId) is null)
                {
                    return Confirm(host.Runtime, operations, antiforgery, context, organization, project, buildId, mode, navigation);
                }

                var (_, isNew) = operations.Accept(runtime, organization, buildId, full.Value);
                var target = QueryHelpers.AddQueryString(
                    BuildsWeb.WithContext(DetailPath(organization, project, buildId), navigation),
                    ResultParameter, isNew ? ResultQueued : ResultInProgress);
                return Results.Redirect(target);
            });

        endpoints.MapMethods(ListPath + "/{**rest}", ReadMethods, (HttpContext context) => WebShell.NotFound(context.Request.Path.Value ?? ListPath));
    }

    public static string DetailPath(string organization, string project, int buildId) =>
        $"{ListPath}/{Uri.EscapeDataString(organization)}/{Uri.EscapeDataString(project)}/{buildId.ToString(CultureInfo.InvariantCulture)}";

    public static string DetailPath(BuildSummary build) => DetailPath(build.Organization, build.Project, build.BuildId);

    public static string QueuePath(BuildSummary build, bool full) =>
        DetailPath(build) + (full ? "/queue?mode=full" : "/queue?mode=normal");

    /// <summary>
    /// Loads the analysis view for a cached build. The standalone view also resolves the full
    /// diagnosis (with legacy recovery) and known-issue links; the embedded build summary does not.
    /// </summary>
    public static (int Status, AnalysisViewModel? Model) Load(
        TigerRuntime? runtime, AnalysisOperations operations, string organization, string project, int buildId, NavigationContext context, bool standalone)
    {
        if (runtime is null)
        {
            return (StatusCodes.Status503ServiceUnavailable, null);
        }

        var build = BuildQueries.GetBuild(runtime.Database, organization, project, buildId);
        return build is null
            ? (StatusCodes.Status404NotFound, null)
            : (StatusCodes.Status200OK, Load(runtime, operations, build.Summary, context, standalone));
    }

    public static AnalysisViewModel Load(TigerRuntime runtime, AnalysisOperations operations, BuildSummary build, NavigationContext context, bool standalone)
    {
        var analysis = runtime.Database.GetBuildAnalysis(build.Organization, build.BuildId);
        var progress = operations.GetProgress(runtime, build.Organization, build.BuildId, analysis);
        string? diagnosis = null;
        IReadOnlyList<KnownIssueLine>? knownIssues = null;
        if (analysis?.DiagnosisSummary is not null)
        {
            if (!standalone)
            {
                diagnosis = AnalysisQueries.GetPreview(analysis.DiagnosisSummary);
            }
            else if (analysis.Category == "known-issue")
            {
                knownIssues = AnalysisQueries.ParseKnownIssues(runtime.Database, analysis.DiagnosisSummary);
            }
            else
            {
                diagnosis = AnalysisQueries.GetDiagnosisSummary(analysis);
            }
        }

        return new AnalysisViewModel(build, analysis, progress, diagnosis, knownIssues,
            AnalysisOperations.UnavailableReason(runtime), runtime.ServiceLog.LocalTimeZone, context);
    }

    public static string LogDirectory(TigerRuntime runtime) =>
        Path.Combine(runtime.Context.ConfigDirectory, TigerUtils.AnalysisLogsDirectoryName);

    private static bool? ParseMode(string mode) => mode switch
    {
        "normal" => false,
        "full" => true,
        _ => null,
    };

    private static IResult Log(TigerRuntime? runtime, HttpContext context, string organization, string project, int buildId)
    {
        var navigation = NavigationContext.Parse(context.Request.Query[NavigationContext.FromParameter]);
        var identity = new BuildIdentity(organization, project, buildId);
        var build = runtime is null ? null : BuildQueries.GetBuild(runtime.Database, organization, project, buildId);
        var analysis = build is null ? null : runtime!.Database.GetBuildAnalysis(organization, buildId);
        var download = context.Request.Query["download"] == "1";
        var showAll = context.Request.Query["all"] == "1";
        var log = analysis is null ? null
            : AnalysisQueries.ReadLog(analysis.LogPath, download ? 0 : showAll ? null : AnalysisQueries.LogDisplayLimit, LogDirectory(runtime!));
        if (download && log is { State: AnalysisLogState.Available })
        {
            var name = $"tiger-analysis-{organization}-{project}-{buildId.ToString(CultureInfo.InvariantCulture)}.md";
            return Results.File(Path.GetFullPath(analysis!.LogPath!), "text/markdown; charset=utf-8", name);
        }

        return Page<AnalysisLogPage>(runtime is null ? 503 : log is { State: AnalysisLogState.Available } ? 200 : 404, new()
        {
            [nameof(AnalysisLogPage.Identity)] = identity,
            [nameof(AnalysisLogPage.Context)] = navigation,
            [nameof(AnalysisLogPage.Ready)] = runtime is not null,
            [nameof(AnalysisLogPage.Build)] = build?.Summary,
            [nameof(AnalysisLogPage.Analysis)] = analysis,
            [nameof(AnalysisLogPage.Log)] = log,
        });
    }

    private static IResult Confirm(
        TigerRuntime? runtime, AnalysisOperations operations, IAntiforgery antiforgery, HttpContext context,
        string organization, string project, int buildId, string mode, NavigationContext navigation)
    {
        var (status, model) = Load(runtime, operations, organization, project, buildId, navigation, standalone: false);
        var full = ParseMode(mode);
        if (status == StatusCodes.Status200OK && full is null)
        {
            status = StatusCodes.Status400BadRequest;
        }
        else if (status == StatusCodes.Status200OK && model!.QueueUnavailable is not null)
        {
            status = StatusCodes.Status503ServiceUnavailable;
        }

        var tokens = antiforgery.GetAndStoreTokens(context);
        return Page<AnalysisQueuePage>(status, new()
        {
            [nameof(AnalysisQueuePage.Identity)] = new BuildIdentity(organization, project, buildId),
            [nameof(AnalysisQueuePage.Context)] = navigation,
            [nameof(AnalysisQueuePage.Ready)] = runtime is not null,
            [nameof(AnalysisQueuePage.Model)] = model,
            [nameof(AnalysisQueuePage.Full)] = full,
            [nameof(AnalysisQueuePage.TokenField)] = tokens.FormFieldName,
            [nameof(AnalysisQueuePage.Token)] = tokens.RequestToken,
        });
    }

    private static RazorComponentResult Page<T>(int status, Dictionary<string, object?> parameters)
        where T : Microsoft.AspNetCore.Components.IComponent => new RazorComponentResult<T>(parameters) { StatusCode = status };
}

public sealed record AnalysisRow(BuildAnalysisInfo Analysis, AnalysisProgress Progress, string? Preview);

public sealed record AnalysisListModel(IReadOnlyList<AnalysisRow> Rows, TimeZoneInfo TimeZone);

/// <summary>
/// The shared analysis view (BLD-7, ANL-2). <see cref="Diagnosis"/> is the full (recovered)
/// diagnosis in the standalone view and the one-line preview in the build summary;
/// <see cref="KnownIssues"/> is set instead for known-issue analyses in the standalone view.
/// <see cref="QueueUnavailable"/> explains why queue actions are not offered.
/// </summary>
public sealed record AnalysisViewModel(
    BuildSummary Build,
    BuildAnalysisInfo? Analysis,
    AnalysisProgress Progress,
    string? Diagnosis,
    IReadOnlyList<KnownIssueLine>? KnownIssues,
    string? QueueUnavailable,
    TimeZoneInfo TimeZone,
    NavigationContext Context)
{
    public bool HasResult => Analysis is not null
        && Progress.State is AnalysisProgressState.Succeeded or AnalysisProgressState.KnownIssue or AnalysisProgressState.Failed;
}
