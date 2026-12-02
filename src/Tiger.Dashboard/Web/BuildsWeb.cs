using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using Tiger.Dashboard.Web.Components;

namespace Tiger.Dashboard.Web;

/// <summary>
/// The Builds area: the filtered build list, filter help and build detail. Routes
/// resolve identity, data and navigation context; <see cref="BuildTable"/> and
/// <see cref="BuildDetail"/> own the presentation.
/// </summary>
internal static class BuildsWeb
{
    public const string ListPath = "/builds";
    public const string HelpPath = "/builds/help";
    public const string FilterParameter = "filter";

    /// <summary>
    /// Field-by-field filter form parameters. A request carrying any of them (and no
    /// <see cref="FilterParameter"/>) is converted to the equivalent expression and redirected to
    /// the canonical <c>/builds?filter=</c> URL.
    /// </summary>
    public static readonly IReadOnlyList<string> FieldParameters = ["repo", "def", "id", "result", "kind", "branch", "pr"];

    private static readonly string[] ReadMethods = [HttpMethods.Get, HttpMethods.Head];

    public static void MapBuilds(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods(ListPath, ReadMethods, (TigerRuntimeHostedService runtimeHost, BuildPrioritizer prioritizer, HttpContext context) =>
            List(runtimeHost.Runtime, prioritizer, context));

        endpoints.MapMethods(HelpPath, ReadMethods, (HttpContext context) =>
            new RazorComponentResult<BuildsHelpPage>(new Dictionary<string, object?>
            {
                [nameof(BuildsHelpPage.Context)] = NavigationContext.Parse(context.Request.Query[NavigationContext.FromParameter]),
            }));

        endpoints.MapMethods($"{ListPath}/{{organization}}/{{project}}/{{buildId:int}}", ReadMethods,
            (string organization, string project, int buildId, TigerRuntimeHostedService runtimeHost, BuildPrioritizer prioritizer, AnalysisOperations operations, HttpContext context) =>
                Detail(runtimeHost.Runtime, prioritizer, operations, context, organization, project, buildId));

        endpoints.MapMethods($"{ListPath}/{{**rest}}", ReadMethods, (HttpContext context) => WebShell.NotFound(context.Request.Path.Value ?? ListPath));
    }

    /// <summary>
    /// The canonical list URL for a filter expression; <c>/builds</c> when it is empty.
    /// </summary>
    public static string ListUrl(string? expression) =>
        string.IsNullOrWhiteSpace(expression) ? ListPath : $"{ListPath}?{FilterParameter}={Uri.EscapeDataString(expression)}";

    public static string DetailPath(BuildSummary build) =>
        $"{ListPath}/{Uri.EscapeDataString(build.Organization)}/{Uri.EscapeDataString(build.Project)}/{build.BuildId.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// A link to a page that keeps <paramref name="context"/> as its origin.
    /// </summary>
    public static string WithContext(string path, NavigationContext context) =>
        context.ReturnPath is null ? path : QueryHelpers.AddQueryString(path, NavigationContext.FromParameter, context.ReturnPath);

    private static IResult List(TigerRuntime? runtime, BuildPrioritizer prioritizer, HttpContext context)
    {
        var query = context.Request.Query;
        if (runtime is null)
        {
            return Page<BuildsPage>(StatusCodes.Status503ServiceUnavailable, new()
            {
                [nameof(BuildsPage.Model)] = null,
            });
        }

        if (!query.ContainsKey(FilterParameter) && FieldParameters.Any(query.ContainsKey))
        {
            var (fieldFilter, error) = FromFields(query);
            if (fieldFilter is not null)
            {
                return Results.Redirect(ListUrl(fieldFilter.ToExpression()));
            }

            return Page<BuildsPage>(StatusCodes.Status400BadRequest, new()
            {
                [nameof(BuildsPage.Model)] = new BuildListModel(new BuildFilter(), "", [], CacheIsEmpty: false, TimeZone(runtime), error),
            });
        }

        var expression = First(query[FilterParameter]) ?? "";
        var filter = BuildFilter.Parse(expression);
        var builds = BuildQueries.ListBuilds(runtime.Database, filter);
        var cacheIsEmpty = builds.Count == 0 && (!filter.IsActive || !BuildQueries.HasBuilds(runtime.Database));
        if (HttpMethods.IsGet(context.Request.Method))
        {
            prioritizer.Prioritize(runtime.Ingestion, builds);
        }

        return Page<BuildsPage>(StatusCodes.Status200OK, new()
        {
            [nameof(BuildsPage.Model)] = new BuildListModel(filter, expression, builds, cacheIsEmpty, TimeZone(runtime), FieldError: null),
        });
    }

    private static IResult Detail(TigerRuntime? runtime, BuildPrioritizer prioritizer, AnalysisOperations operations, HttpContext context, string organization, string project, int buildId)
    {
        var navigation = NavigationContext.Parse(First(context.Request.Query[NavigationContext.FromParameter]));
        var identity = new BuildIdentity(organization, project, buildId);
        if (runtime is null)
        {
            return Page<BuildDetailPage>(StatusCodes.Status503ServiceUnavailable, new()
            {
                [nameof(BuildDetailPage.Identity)] = identity,
                [nameof(BuildDetailPage.Context)] = navigation,
                [nameof(BuildDetailPage.Ready)] = false,
            });
        }

        var record = BuildQueries.GetBuild(runtime.Database, organization, project, buildId);
        if (record is null)
        {
            return Page<BuildDetailPage>(StatusCodes.Status404NotFound, new()
            {
                [nameof(BuildDetailPage.Identity)] = identity,
                [nameof(BuildDetailPage.Context)] = navigation,
                [nameof(BuildDetailPage.Ready)] = true,
            });
        }

        var build = record.Summary;
        if (HttpMethods.IsGet(context.Request.Method))
        {
            prioritizer.Prioritize(runtime.Ingestion, [build]);
        }

        var pullRequest = build.PrNumber is { } prNumber && build.RepositoryName is { } repository
            ? BuildQueries.GetPullRequest(runtime.Database, repository, prNumber)
            : null;

        BuildFailureDetails? failures = null;
        if (build.IsIngestionComplete && !BuildDisplay.IsCanceled(build.Result))
        {
            failures = new BuildFailureDetails(
                BuildQueries.GetFailedJobs(runtime.Database, organization, buildId),
                BuildQueries.GetFailedTests(runtime.Database, organization, project, buildId),
                BuildQueries.CountFailedTests(runtime.Database, organization, project, buildId),
                BuildQueries.GetFailedHelixItems(runtime.Database, organization, project, buildId, limit: -1));
        }

        return Page<BuildDetailPage>(StatusCodes.Status200OK, new()
        {
            [nameof(BuildDetailPage.Identity)] = identity,
            [nameof(BuildDetailPage.Context)] = navigation,
            [nameof(BuildDetailPage.Ready)] = true,
            [nameof(BuildDetailPage.Model)] = new BuildDetailModel(
                record,
                pullRequest,
                failures,
                ListPosition(runtime.Database, navigation, build),
                TimeZone(runtime),
                context.Request.Query["helix"] == "all",
                AnalysisWeb.Load(runtime, operations, build, new(WithContext(DetailPath(build), navigation)), standalone: false)),
        });
    }

    /// <summary>
    /// The build's place in the list it was opened from, so next/previous follow that list. Only
    /// a Builds list return path (<c>/builds</c> plus its filter) provides list context.
    /// </summary>
    private static BuildListPosition? ListPosition(TigerDatabase database, NavigationContext navigation, BuildSummary build)
    {
        if (navigation.ReturnPath is not { } returnPath)
        {
            return null;
        }

        var queryStart = returnPath.IndexOf('?');
        var path = queryStart < 0 ? returnPath : returnPath[..queryStart];
        if (!string.Equals(path, ListPath, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var returnQuery = QueryHelpers.ParseQuery(queryStart < 0 ? null : returnPath[queryStart..]);
        var filter = BuildFilter.Parse(returnQuery.TryGetValue(FilterParameter, out var values) ? First(values) : null);
        var builds = BuildQueries.ListBuilds(database, filter);
        var index = builds.FindIndex(b => b.BuildId == build.BuildId && b.Organization == build.Organization && b.Project == build.Project);
        if (index < 0)
        {
            return new BuildListPosition(-1, builds.Count, null, null);
        }

        return new BuildListPosition(
            index,
            builds.Count,
            index > 0 ? WithContext(DetailPath(builds[index - 1]), navigation) : null,
            index < builds.Count - 1 ? WithContext(DetailPath(builds[index + 1]), navigation) : null);
    }

    /// <summary>
    /// Builds a filter from the field-by-field form. Values cannot contain whitespace because the
    /// expression syntax separates terms with spaces.
    /// </summary>
    private static (BuildFilter? Filter, string? Error) FromFields(IQueryCollection query)
    {
        var filter = new BuildFilter();
        foreach (var name in FieldParameters)
        {
            var value = First(query[name])?.Trim();
            if (string.IsNullOrEmpty(value) || ((name == "result" || name == "kind") && value == "all"))
            {
                continue;
            }

            if (value.Any(char.IsWhiteSpace))
            {
                return (null, $"The {name} value cannot contain spaces.");
            }

            switch (name)
            {
                case "repo":
                    filter.RepoPattern = value;
                    break;
                case "def":
                    filter.DefinitionPattern = value;
                    break;
                case "id":
                    filter.IdPattern = value;
                    break;
                case "result":
                    filter.ResultPattern = value;
                    break;
                case "kind":
                    filter.KindPattern = value;
                    break;
                case "branch":
                    filter.BranchPattern = value;
                    break;
                case "pr":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var pr))
                    {
                        return (null, "The PR value must be a pull request number.");
                    }

                    filter.PrNumber = pr;
                    break;
            }
        }

        return (filter, null);
    }

    private static string? First(StringValues values) => values.Count > 0 ? values[0] : null;

    private static TimeZoneInfo TimeZone(TigerRuntime runtime) => runtime.ServiceLog.LocalTimeZone;

    private static RazorComponentResult Page<TComponent>(int statusCode, Dictionary<string, object?> parameters)
        where TComponent : Microsoft.AspNetCore.Components.IComponent =>
        new RazorComponentResult<TComponent>(parameters) { StatusCode = statusCode };
}

public sealed record BuildIdentity(string Organization, string Project, int BuildId)
{
    public string Label => $"#{BuildId.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>
/// The list page model. <see cref="Expression"/> is the filter text as entered;
/// <see cref="CacheIsEmpty"/> distinguishes "nothing ingested yet" from "nothing matches".
/// </summary>
public sealed record BuildListModel(
    BuildFilter Filter, string Expression, IReadOnlyList<BuildSummary> Builds, bool CacheIsEmpty, TimeZoneInfo TimeZone, string? FieldError)
{
    /// <summary>
    /// The canonical URL of this list, used as the <c>from</c> context of its links.
    /// </summary>
    public string Url => BuildsWeb.ListUrl(Filter.ToExpression());
}

/// <summary>
/// Failure summaries, present only when ingestion completed for a build that was not canceled;
/// otherwise their absence must not read as "no failures".
/// </summary>
public sealed record BuildFailureDetails(
    IReadOnlyList<string> FailedJobs, IReadOnlyList<FailedTestRow> FailedTests, int FailedTestCount, IReadOnlyList<HelixFailureRow> HelixItems);

/// <summary>
/// Position in the originating list. <see cref="Index"/> is -1 when the build is no longer in
/// that list (for example it fell out of the latest 50).
/// </summary>
public sealed record BuildListPosition(int Index, int Count, string? PreviousHref, string? NextHref);

public sealed record BuildDetailModel(
    BuildRecord Record,
    (string Title, string Author)? PullRequest,
    BuildFailureDetails? Failures,
    BuildListPosition? Position,
    TimeZoneInfo TimeZone,
    bool ExpandHelix = false,
    AnalysisViewModel? Analysis = null);

/// <summary>
/// Display labels shared by the build components. Build outcome and ingestion progress are
/// separate: a build's result comes from AzDO, while ingestion says whether Tiger has its
/// failure details yet.
/// </summary>
internal static class BuildDisplay
{
    public static bool IsCanceled(string? result) => string.Equals(result, "canceled", StringComparison.OrdinalIgnoreCase);

    public static string ResultText(string? result) => result switch
    {
        "succeeded" => "Succeeded",
        "failed" => "Failed",
        "partiallySucceeded" => "Partially succeeded",
        "canceled" => "Canceled",
        null => "No result",
        _ => result,
    };

    public static string ResultClass(string? result) => result switch
    {
        "succeeded" => "result result-succeeded",
        "failed" => "result result-failed",
        "partiallySucceeded" => "result result-partial",
        _ => "result",
    };

    public static string IngestionText(string status) => status switch
    {
        "complete" => "Ingested",
        "pending" => "Queued",
        "running" => "Ingesting",
        "failed" => "Retrying",
        "abandoned" => "Abandoned",
        _ => status,
    };

    public static string IngestionClass(string status) => $"ingestion ingestion-{status}";

    /// <summary>
    /// Why failure details are missing for a build whose details are not available.
    /// </summary>
    public static string MissingDetailReason(BuildSummary build) => build.IngestionStatus switch
    {
        "complete" when IsCanceled(build.Result) => "Tiger does not ingest failure details for canceled builds.",
        "pending" => "Ingestion is queued; failure details are not known yet.",
        "running" => "Ingestion is in progress; failure details are not known yet.",
        "failed" => "Ingestion failed and will be retried; failure details are not known yet.",
        "abandoned" => "Ingestion was abandoned after repeated failures; failure details are not available.",
        _ => $"Ingestion status is {build.IngestionStatus}; failure details are not known.",
    };

    public static string Branch(BuildSummary build) => Investigation.SimplifyBranch(build.SourceBranch);

    public static string? IsoTime(string? value) =>
        TryParseUtc(value, out var utc) ? utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) : null;

    public static string FormatTime(string? value, TimeZoneInfo timeZone)
    {
        if (value is null)
        {
            return "-";
        }

        return TryParseUtc(value, out var utc)
            ? TimeZoneInfo.ConvertTimeFromUtc(utc, timeZone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : value;
    }

    private static bool TryParseUtc(string? value, out DateTime utc)
    {
        if (value is not null && DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc))
        {
            return true;
        }

        utc = default;
        return false;
    }
}
