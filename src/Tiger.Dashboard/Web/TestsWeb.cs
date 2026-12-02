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
        endpoints.MapMethods(FailurePath, ReadMethods, (HttpContext context, TigerRuntimeHostedService host) =>
            Detail(context, host.Runtime, null));
        endpoints.MapMethods($"{FailurePath}/{{organization}}/{{project}}/{{runId:int}}/{{resultId:int}}", ReadMethods,
            (HttpContext context, TigerRuntimeHostedService host, string organization, string project, int runId, int resultId) =>
                Detail(context, host.Runtime, new(organization, project, runId, resultId)));
        endpoints.MapMethods($"{ListPath}/{{**rest}}", ReadMethods,
            (HttpContext context) => WebShell.NotFound(context.Request.Path.Value ?? ListPath));
    }

    public static string ListUrl(string? expression) =>
        string.IsNullOrWhiteSpace(expression) ? ListPath : QueryHelpers.AddQueryString(ListPath, "filter", expression);

    public static string DetailUrl(string name, FailureIdentity? occurrence = null) =>
        QueryHelpers.AddQueryString(occurrence is null ? FailurePath :
            $"{FailurePath}/{Uri.EscapeDataString(occurrence.Organization)}/{Uri.EscapeDataString(occurrence.Project)}/{occurrence.RunId}/{occurrence.ResultId}",
            "name", name);

    private static IResult Detail(HttpContext context, TigerRuntime? runtime, FailureIdentity? identity)
    {
        var name = context.Request.Query["name"].ToString();
        var navigation = NavigationContext.Parse(context.Request.Query["from"]);
        var origin = NavigationContext.Parse(context.Request.Query["origin"]).ReturnPath;
        var wrap = context.Request.Query["wrap"] != "off";
        var occurrence = runtime is null ? null : TestQueries.GetOccurrence(runtime.Database, name, identity);
        var info = runtime is not null && occurrence is not null
            ? Investigation.LoadFailureDetail(runtime.Database, occurrence)
            : null;
        return Page<FailurePage>(runtime is null ? 503 : occurrence is null ? 404 : 200, new()
        {
            [nameof(FailurePage.Name)] = name,
            [nameof(FailurePage.Context)] = navigation,
            [nameof(FailurePage.Ready)] = runtime is not null,
            [nameof(FailurePage.Model)] = occurrence is null || info is null ? null : new FailureDetailModel(
                occurrence, info, identity is not null, navigation, origin, wrap,
                TestQueries.RelatedBuilds(runtime!.Database, name), runtime.ServiceLog.LocalTimeZone),
        });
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

    public string WrapUrl => QueryHelpers.AddQueryString(
        QueryHelpers.AddQueryString(BaseUrl, new Dictionary<string, string?> { ["origin"] = Origin }), "wrap", Wrap ? "off" : "on");
}
