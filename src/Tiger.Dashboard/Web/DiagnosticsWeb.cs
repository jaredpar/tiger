using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Tiger.Dashboard.Web.Components;

namespace Tiger.Dashboard.Web;

internal static class DiagnosticsWeb
{
    private static readonly string[] ReadMethods = [HttpMethods.Get, HttpMethods.Head];

    public static void MapDiagnostics(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods("/builds/{organization}/{project}/{buildId:int}/jobs", ReadMethods,
            (string organization, string project, int buildId, HttpContext context, TigerRuntimeHostedService host) =>
            {
                var navigation = NavigationContext.Parse(context.Request.Query["from"]);
                var build = host.Runtime is null ? null : BuildQueries.GetBuild(host.Runtime.Database, organization, project, buildId);
                var issues = build is { Summary.IsIngestionComplete: true } && !BuildDisplay.IsCanceled(build.Summary.Result)
                    ? BuildQueries.GetTimelineIssues(host.Runtime!.Database, organization, buildId) : [];
                return Page<JobIssuesPage>(host.Runtime is null ? 503 : build is null ? 404 : 200, new()
                {
                    [nameof(JobIssuesPage.Ready)] = host.Runtime is not null,
                    [nameof(JobIssuesPage.Build)] = build,
                    [nameof(JobIssuesPage.Model)] = new JobIssuesModel(context.Request.Path, navigation, issues,
                        context.Request.Query["severity"] != "all", context.Request.Query["wrap"] != "off",
                        context.Request.Query["issues"] == "all"),
                });
            });

        endpoints.MapMethods("/helix/work-item", ReadMethods, (HttpContext context, TigerRuntimeHostedService host) =>
        {
            var job = context.Request.Query["job"].ToString();
            var item = context.Request.Query["item"].ToString();
            var model = host.Runtime is null ? null :
                HelixQueries.Load(host.Runtime.Database, job, string.IsNullOrWhiteSpace(item) ? null : item);
            return Page<HelixPage>(host.Runtime is null ? 503 : model is { IsCached: true } ? 200 : 404, new()
            {
                [nameof(HelixPage.Model)] = model,
                [nameof(HelixPage.Context)] = NavigationContext.Parse(context.Request.Query["from"]),
            });
        });
    }

    public static string HelixUrl(string job, string item, NavigationContext context) =>
        BuildsWeb.WithContext(QueryHelpers.AddQueryString("/helix/work-item",
            new Dictionary<string, string?> { ["job"] = job, ["item"] = item }), context);

    public static string? SafeExternalUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http")
            ? uri.AbsoluteUri : null;

    private static RazorComponentResult Page<T>(int status, Dictionary<string, object?> parameters)
        where T : Microsoft.AspNetCore.Components.IComponent => new RazorComponentResult<T>(parameters) { StatusCode = status };
}

public sealed record JobIssuesModel(
    string Path, NavigationContext Context, IReadOnlyList<TimelineIssue> Issues, bool ErrorsOnly, bool Wrap, bool Expand)
{
    public const int IssueLimit = 10;

    public string Url(bool? errorsOnly = null, bool? wrap = null, bool? expand = null) =>
        BuildsWeb.WithContext(QueryHelpers.AddQueryString(Path, new Dictionary<string, string?>
        {
            ["severity"] = (errorsOnly ?? ErrorsOnly) ? null : "all",
            ["wrap"] = (wrap ?? Wrap) ? null : "off",
            ["issues"] = (expand ?? Expand) ? "all" : null,
        }), Context);
}
