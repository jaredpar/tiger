using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Tiger.Dashboard.Web.Components;

namespace Tiger.Dashboard.Web;

internal static class TestsWeb
{
    public const string ListPath = "/tests";
    public const string HelpPath = "/tests/help";
    public const string FailurePath = "/tests/failure";
    public const string GistSuffix = "/gist";
    private static readonly string[] ReadMethods = [HttpMethods.Get, HttpMethods.Head];

    public static void MapTests(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods(ListPath, ReadMethods, (HttpContext context, TigerRuntimeHostedService host) =>
        {
            var expression = context.Request.Query["filter"].ToString();
            var filter = TestFilter.Parse(expression);
            return Page<TestsPage>(host.Runtime is null ? 503 : 200, new()
            {
                [nameof(TestsPage.Model)] = host.Runtime is null ? null :
                    new TestListModel(filter, expression, TestQueries.List(host.Runtime.Database, filter),
                        BuildQueries.HasBuilds(host.Runtime.Database)),
            });
        });
        endpoints.MapMethods(HelpPath, ReadMethods, (HttpContext context) => Page<TestsHelpPage>(200, new()
        {
            [nameof(TestsHelpPage.Context)] = NavigationContext.Parse(context.Request.Query["from"]),
        }));
        const string occurrenceRoute = $"{FailurePath}/{{organization}}/{{project}}/{{runId:int}}/{{resultId:int}}";
        foreach (var gist in new[] { false, true })
        {
            var suffix = gist ? GistSuffix : "";
            var isGist = gist;
            endpoints.MapMethods(FailurePath + suffix, ReadMethods,
                (HttpContext context, TigerRuntimeHostedService host, FailureGistOperations operations, IAntiforgery antiforgery) =>
                    Detail(context, host.Runtime, operations, antiforgery, null, isGist));
            endpoints.MapMethods(occurrenceRoute + suffix, ReadMethods,
                (HttpContext context, TigerRuntimeHostedService host, FailureGistOperations operations, IAntiforgery antiforgery,
                    string organization, string project, int runId, int resultId) =>
                    Detail(context, host.Runtime, operations, antiforgery, new(organization, project, runId, resultId), isGist));
        }
        endpoints.MapPost(FailurePath + GistSuffix,
            (HttpContext context, TigerRuntimeHostedService host, FailureGistOperations operations, IAntiforgery antiforgery) =>
                PublishAsync(context, host.Runtime, operations, antiforgery, null));
        endpoints.MapPost(occurrenceRoute + GistSuffix,
            (HttpContext context, TigerRuntimeHostedService host, FailureGistOperations operations, IAntiforgery antiforgery,
                string organization, string project, int runId, int resultId) =>
                PublishAsync(context, host.Runtime, operations, antiforgery, new(organization, project, runId, resultId)));
        endpoints.MapMethods($"{ListPath}/{{**rest}}", ReadMethods,
            (HttpContext context) => WebShell.NotFound(context.Request.Path.Value ?? ListPath));
    }

    public static string ListUrl(string? expression) =>
        string.IsNullOrWhiteSpace(expression) ? ListPath : QueryHelpers.AddQueryString(ListPath, "filter", expression);

    public static string DetailUrl(string name, FailureIdentity? occurrence = null) =>
        QueryHelpers.AddQueryString(DetailPath(occurrence), "name", name);

    public static string DetailPath(FailureIdentity? occurrence) => occurrence is null ? FailurePath :
        $"{FailurePath}/{Uri.EscapeDataString(occurrence.Organization)}/{Uri.EscapeDataString(occurrence.Project)}/{occurrence.RunId}/{occurrence.ResultId}";

    private static IResult Detail(HttpContext context, TigerRuntime? runtime, FailureGistOperations operations, IAntiforgery antiforgery,
        FailureIdentity? identity, bool gist, string? error = null, int? status = null)
    {
        var name = context.Request.Query["name"].ToString();
        var navigation = NavigationContext.Parse(context.Request.Query["from"]);
        var origin = NavigationContext.Parse(context.Request.Query["origin"]).ReturnPath;
        var wrap = context.Request.Query["wrap"] != "off";
        var occurrence = runtime is null ? null : TestQueries.GetOccurrence(runtime.Database, name, identity);
        var info = runtime is not null && occurrence is not null
            ? Investigation.LoadFailureDetail(runtime.Database, occurrence)
            : null;
        var model = occurrence is null || info is null ? null : new FailureDetailModel(
            occurrence, info, identity is not null, navigation, origin, wrap,
            TestQueries.RelatedBuilds(runtime!.Database, name), runtime.ServiceLog.LocalTimeZone);
        var requested = context.Request.Query.ContainsKey("operation");
        var operation = operations.Find(context.Request.Query["operation"], name, identity);
        string? content = null;
        if (model is not null && gist)
        {
            if (requested && operation is null)
            {
                status = 409;
                error = "This publication preview has expired or is invalid. Review a new snapshot before publishing.";
            }
            else
            {
                content = operation?.Content ?? FailureGistMarkdown.Render(model);
                if (content.Length > FailureGistOperations.PublicationLimit)
                {
                    status = 409;
                    error = "This failure snapshot exceeds the 1,000,000-character publication limit. No publication was accepted.";
                    content = null;
                }
                else
                {
                    operation ??= operations.Preview(name, identity, content);
                    if (context.Request.Query["download"] == "1")
                    {
                        return Results.Text(operation.Content, "text/markdown; charset=utf-8");
                    }
                }
            }
        }
        else if (runtime is not null && requested && operation is null && error is null)
        {
            error = "The operation is no longer tracked. Tiger may have restarted. Check your GitHub gists before retrying publication.";
        }
        var tokens = antiforgery.GetAndStoreTokens(context);
        return Page<FailurePage>(runtime is null ? 503 : model is null ? 404 : status ?? 200, new()
        {
            [nameof(FailurePage.Name)] = name,
            [nameof(FailurePage.Context)] = navigation,
            [nameof(FailurePage.Ready)] = runtime is not null,
            [nameof(FailurePage.Model)] = model,
            [nameof(FailurePage.Gist)] = gist,
            [nameof(FailurePage.Operation)] = operation,
            [nameof(FailurePage.Content)] = content,
            [nameof(FailurePage.Source)] = context.Request.Query["view"] == "source",
            [nameof(FailurePage.Error)] = error,
            [nameof(FailurePage.TokenField)] = tokens.FormFieldName,
            [nameof(FailurePage.Token)] = tokens.RequestToken,
        });
    }

    private static async Task<IResult> PublishAsync(HttpContext context, TigerRuntime? runtime, FailureGistOperations operations,
        IAntiforgery antiforgery, FailureIdentity? identity)
    {
        if (runtime is null)
        {
            return Detail(context, runtime, operations, antiforgery, identity, gist: false);
        }
        var name = context.Request.Query["name"].ToString();
        var form = await context.Request.ReadFormAsync();
        var preview = operations.Find(form["operation"], name, identity);
        var publication = preview is null ? null : operations.Publish(runtime, preview);
        if (publication is null)
        {
            return Detail(context, runtime, operations, antiforgery, identity, gist: false,
                error: "This publication preview has expired or is invalid. Open Publish secret gist to review a new snapshot.", status: 409);
        }
        var navigation = NavigationContext.Parse(context.Request.Query["from"]);
        // Block until gh finishes so the redirect lands on the final result, never an in-progress state.
        // The publication is process-owned, so a disconnected browser does not cancel it.
        await operations.WaitAsync(publication.ReusedOperationId ?? publication.Id);
        return Results.Redirect(QueryHelpers.AddQueryString(
            BuildsWeb.WithContext(DetailUrl(name, identity), navigation), "operation", publication.Id));
    }

    private static RazorComponentResult Page<T>(int status, Dictionary<string, object?> parameters)
        where T : Microsoft.AspNetCore.Components.IComponent => new RazorComponentResult<T>(parameters) { StatusCode = status };
}

public sealed record TestListModel(TestFilter Filter, string Expression, IReadOnlyList<FailureSummary> Tests, bool HasBuilds)
{
    public string Url => TestsWeb.ListUrl(Filter.ToExpression());
}

public sealed record FailureDetailModel(
    FailureOccurrence Occurrence, Investigation.TestDetailInfo Info, bool IsOccurrence, NavigationContext Context,
    string? Origin, bool Wrap, IReadOnlyList<BuildSummary> History, TimeZoneInfo TimeZone)
{
    private string BaseUrl => BuildsWeb.WithContext(TestsWeb.DetailUrl(Info.TestName, IsOccurrence ? Occurrence.Identity : null), Context);

    public string Url => QueryHelpers.AddQueryString(BaseUrl, new Dictionary<string, string?>
    {
        ["origin"] = Origin,
        ["wrap"] = Wrap ? null : "off",
    });

    public string LatestUrl => QueryHelpers.AddQueryString(
        BuildsWeb.WithContext(TestsWeb.DetailUrl(Info.TestName), Context), new Dictionary<string, string?>
        {
            ["origin"] = IsOccurrence ? Url : Origin,
        });

    public string GistPath => TestsWeb.DetailPath(IsOccurrence ? Occurrence.Identity : null) + TestsWeb.GistSuffix;

    public string GistUrl => BuildsWeb.WithContext(QueryHelpers.AddQueryString(GistPath, "name", Info.TestName), Context);

    /// <summary>The <see cref="GistUrl"/> query string as a suffix starting with '&amp;'.</summary>
    public string GistQuerySuffix => "&" + GistUrl[(GistUrl.IndexOf('?') + 1)..];

    public string OperationUrl(string id) => QueryHelpers.AddQueryString(Url, "operation", id);
}
