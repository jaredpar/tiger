using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Tiger.Dashboard.Web.Components;

namespace Tiger.Dashboard.Web;

internal static class AgentComposerWeb
{
    private static readonly string[] ReadMethods = [HttpMethods.Get, HttpMethods.Head];

    public static string TestPath(FailureDetailModel model) =>
        QueryHelpers.AddQueryString($"/agents/compose/test/{Uri.EscapeDataString(model.Info.Org)}/{Uri.EscapeDataString(model.Info.Project)}/{model.Occurrence.Identity.RunId}/{model.Occurrence.Identity.ResultId}",
            new Dictionary<string, string?>
            {
                ["name"] = model.Info.TestName,
                [BuildsParameter] = model.IsOccurrence ? null : AllBuilds,
                ["from"] = model.Url,
            });

    internal const string BuildsParameter = "builds";
    internal const string AllBuilds = "all";

    public static string AnalysisPath(BuildSummary build, string returnPath) =>
        BuildsWeb.WithContext($"/agents/compose/analysis/{Uri.EscapeDataString(build.Organization)}/{Uri.EscapeDataString(build.Project)}/{build.BuildId}",
            new(returnPath));

    public static string SubmissionPath(string id) => "/agents/submissions/" + id;

    public static void MapAgentComposer(this IEndpointRouteBuilder endpoints)
    {
        MapSource(endpoints, "/agents/compose/test/{organization}/{project}/{first:int}/{second:int}", test: true);
        MapSource(endpoints, "/agents/compose/analysis/{organization}/{project}/{first:int}", test: false);
        endpoints.MapMethods("/agents/submissions/{id}", ReadMethods,
            (string id, HttpContext context, TigerRuntimeHostedService host, AgentSubmissions submissions, IAntiforgery antiforgery) =>
                ShowSubmission(context, antiforgery, host.Runtime, submissions.Find(id)));
        endpoints.MapPost("/agents/submissions/{id}/submit",
            async (string id, HttpContext context, TigerRuntimeHostedService host, AgentSubmissions submissions, IAntiforgery antiforgery) =>
            {
                if (host.Runtime is not { } runtime)
                {
                    return Show(context, antiforgery, null);
                }
                return ShowSubmission(context, antiforgery, runtime, await submissions.SubmitAsync(runtime, id));
            });
        endpoints.MapPost("/agents/submissions/{id}/cancel",
            (string id, HttpContext context, TigerRuntimeHostedService host, AgentSubmissions submissions, IAntiforgery antiforgery) =>
            {
                if (host.Runtime is not { } runtime)
                {
                    return Show(context, antiforgery, null);
                }
                var entry = submissions.Cancel(id);
                return entry is null ? Show(context, antiforgery, runtime, missingReview: true)
                    : Results.Redirect(SubmissionPath(id));
            });
        endpoints.MapPost("/agents/submissions/{id}/{action}", (HttpContext context) => WebShell.NotFound(context.Request.Path));
    }

    /// <summary>Succeeded submissions live on the agent page; every other state renders on the review page.</summary>
    private static IResult ShowSubmission(HttpContext context, IAntiforgery antiforgery, TigerRuntime? runtime, AgentSubmission? entry)
    {
        if (runtime is not null && entry is { State: "Succeeded", SessionId: { } session })
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Redirect(AgentsWeb.PathFor(session));
        }
        var status = !HttpMethods.IsPost(context.Request.Method) ? 200 : entry?.State == "Failed" ? 502 : 409;
        return Show(context, antiforgery, runtime, entry: entry, missingReview: true, status: status);
    }

    private static void MapSource(IEndpointRouteBuilder endpoints, string route, bool test)
    {
        endpoints.MapMethods(route, [.. ReadMethods, HttpMethods.Post],
            async (string organization, string project, int first, HttpContext context, TigerRuntimeHostedService host,
                AgentSubmissions submissions, IAntiforgery antiforgery) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                if (host.Runtime is not { } runtime)
                {
                    return Show(context, antiforgery, null);
                }
                var post = HttpMethods.IsPost(context.Request.Method);
                var form = post ? await context.Request.ReadFormAsync() : null;
                var from = NavigationContext.Parse(post ? form!["from"] : context.Request.Query["from"]);
                var name = post ? form!["name"].ToString() : context.Request.Query["name"].ToString();
                var builds = (post ? form![BuildsParameter] : context.Request.Query[BuildsParameter]).ToString();
                var allBuilds = test && builds == AllBuilds;
                var second = test ? Convert.ToInt32(context.Request.RouteValues["second"]) : 0;
                var draft = Load(runtime, test, organization, project, first, second, name, from.ReturnPath, allBuilds);
                if (draft is null)
                {
                    return Show(context, antiforgery, runtime, error: "The selected failure or analysis is missing or has no context. It may have been removed by retention.", status: 404);
                }
                if (!ValidRepository(draft.Repository))
                {
                    return Show(context, antiforgery, runtime, error: "A GitHub owner/repository could not be resolved from this build. Task creation is unavailable.", status: 409);
                }
                var instructions = form?["instructions"].ToString() ?? "";
                if (post)
                {
                    if (draft.RequireInstructions && string.IsNullOrWhiteSpace(instructions))
                    {
                        return Show(context, antiforgery, runtime, draft, error: "Instructions are required for test-failure tasks.", status: 400, name: name);
                    }
                    try
                    {
                        var entry = submissions.Review(runtime, draft, instructions);
                        return Results.Redirect(SubmissionPath(entry.Id));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        runtime.ServiceLog.Error("Agents", $"Could not save task review: {ex.Message}");
                        return Show(context, antiforgery, runtime, draft, error: $"Could not save task review: {ex.Message}",
                            status: 503, name: name, instructions: instructions);
                    }
                }
                return Show(context, antiforgery, runtime, draft, name: name);
            });
    }

    private static AgentTaskDraft? Load(TigerRuntime runtime, bool test, string org, string project,
        int first, int second, string name, string? returnPath, bool allBuilds)
    {
        if (test)
        {
            var occurrence = TestQueries.GetOccurrence(runtime.Database, name, new(org, project, first, second));
            if (occurrence is null)
            {
                return null;
            }
            var info = Investigation.LoadFailureDetail(runtime.Database, occurrence);
            var repository = Investigation.GetBuildRepository(runtime.Database, org, info.BuildId) ?? "";
            return new($"test:{org}:{project}:{first}:{second}", repository, name, $"Test Failure: {name}",
                Investigation.BuildTestAgentContext(info, repository,
                    allBuilds ? TestQueries.RelatedBuilds(runtime.Database, name) : null), true,
                returnPath ?? TestsWeb.DetailUrl(name, occurrence.Identity), allBuilds);
        }
        var build = BuildQueries.GetBuild(runtime.Database, org, project, first);
        var analysis = build is null ? null : runtime.Database.GetBuildAnalysis(org, first);
        if (analysis is null || string.IsNullOrWhiteSpace(analysis.DiagnosisSummary))
        {
            return null;
        }
        var repo = Investigation.GetBuildRepository(runtime.Database, org, first) ?? "";
        var agentName = $"{analysis.DefinitionName} #{first}";
        return new($"analysis:{org}:{project}:{first}", repo, agentName, $"Build Analysis: {agentName}",
            AgentPrompts.BuildAgentContext(analysis), false, returnPath ?? AnalysisWeb.DetailPath(org, project, first));
    }

    internal static bool ValidRepository(string repository)
    {
        var parts = repository.Split('/');
        return parts.Length == 2 && parts.All(part => part.Length > 0 && part[0] != '-'
            && part is not ("." or "..") && part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'));
    }

    private static IResult Show(HttpContext context, IAntiforgery antiforgery, TigerRuntime? runtime,
        AgentTaskDraft? draft = null, AgentSubmission? entry = null, string? error = null, int status = 200,
        bool missingReview = false, string name = "", string instructions = "")
    {
        context.Response.Headers.CacheControl = "no-store";
        if (runtime is null)
        {
            status = 503;
            error = "Tiger is still starting its background services. Refresh this page in a moment.";
        }
        else if (missingReview && entry is null)
        {
            status = 409;
            error = "This review is missing or expired (reviews are process-local). Check GitHub before starting a new review; a task may already have been created.";
        }
        var tokens = antiforgery.GetAndStoreTokens(context);
        return new RazorComponentResult<AgentComposerPage>(new Dictionary<string, object?>
        {
            [nameof(AgentComposerPage.Draft)] = entry?.Draft ?? draft,
            [nameof(AgentComposerPage.Entry)] = entry,
            [nameof(AgentComposerPage.Error)] = error,
            [nameof(AgentComposerPage.TokenField)] = tokens.FormFieldName,
            [nameof(AgentComposerPage.Token)] = tokens.RequestToken,
            [nameof(AgentComposerPage.FormPath)] = context.Request.Path.Value,
            [nameof(AgentComposerPage.Name)] = name,
            [nameof(AgentComposerPage.Instructions)] = instructions,
        }) { StatusCode = status };
    }
}
