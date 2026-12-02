using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Tiger.Dashboard.Web.Components;

namespace Tiger.Dashboard.Web;

internal static class HealthWeb
{
    private static readonly string[] ReadMethods = [HttpMethods.Get, HttpMethods.Head];
    public const int PublicationLimit = 1_000_000;

    public static string PathFor(HealthReport report) =>
        $"/health/{Uri.EscapeDataString(report.RepositoryDirectory)}/{Uri.EscapeDataString(report.DefinitionDirectory)}";

    public static void MapHealth(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods("/health", ReadMethods, (HttpContext context, TigerRuntimeHostedService host, HealthOperations operations, IAntiforgery antiforgery) =>
            Show(context, host.Runtime, operations, antiforgery));

        const string route = "/health/{repository}/{definition}";
        foreach (var view in new[] { "", "runs", "runs/{run}", "gist" })
        {
            var selected = view;
            endpoints.MapMethods(route + (view.Length == 0 ? "" : "/" + view), ReadMethods,
                (string repository, string definition, HttpContext context, TigerRuntimeHostedService host, HealthOperations operations, IAntiforgery antiforgery) =>
                    Show(context, host.Runtime, operations, antiforgery, repository, definition, selected,
                        context.Request.RouteValues["run"]?.ToString()));
        }

        foreach (var action in new[] { "rerun", "gist" })
        {
            var selected = action;
            endpoints.MapPost(route + "/" + action,
                async (string repository, string definition, HttpContext context, TigerRuntimeHostedService host, HealthOperations operations, IAntiforgery antiforgery) =>
                {
                    if (host.Runtime is not { } runtime || new HealthReports(runtime).Find(repository, definition) is not { } report)
                    {
                        return Show(context, host.Runtime, operations, antiforgery, repository, definition);
                    }
                    var form = await context.Request.ReadFormAsync();
                    HealthOperation operation;
                    if (selected == "rerun")
                    {
                        if (Unavailable(runtime, report) is { } reason)
                        {
                            return Show(context, runtime, operations, antiforgery, repository, definition, error: reason, status: 409);
                        }
                        operation = operations.Evaluate(runtime, report);
                    }
                    else
                    {
                        var preview = operations.Find(form["operation"], report);
                        if (preview is null || preview.Kind != "gist")
                        {
                            return Show(context, runtime, operations, antiforgery, repository, definition,
                                error: "This publication preview has expired or is invalid. Open Publish public gist to review a new snapshot.", status: 409);
                        }
                        var publication = operations.Publish(runtime, preview);
                        if (publication is null)
                        {
                            return Show(context, runtime, operations, antiforgery, repository, definition,
                                error: "This publication preview expired before submission. Review a new snapshot before publishing.", status: 409);
                        }
                        operation = publication;
                    }
                    return Results.Redirect(PathFor(report) + "?operation=" + operation.Id);
                });
        }
        endpoints.MapMethods("/health/{**rest}", ReadMethods,
            (HttpContext context) => WebShell.NotFound(context.Request.Path.Value ?? "/health"));
    }

    private static IResult Show(HttpContext context, TigerRuntime? runtime, HealthOperations operations, IAntiforgery antiforgery,
        string? repository = null, string? definition = null, string view = "", string? run = null, string? error = null, int status = 200)
    {
        var store = runtime is null ? null : new HealthReports(runtime);
        var reports = store?.List();
        var report = repository is null ? null : reports?.SingleOrDefault(item =>
            item.RepositoryDirectory == repository && item.DefinitionDirectory == definition);
        AnalysisLogContent? content = null;
        HealthOperation? operation = null;
        IReadOnlyList<string>? runs = null;
        if (runtime is null)
        {
            status = 503;
            error = "Tiger is still starting its background services. Reload this page in a moment.";
        }
        else if (repository is not null && report is null)
        {
            status = 404;
            error = "This health report was not found. Its files may have been removed.";
        }
        else if (report is not null)
        {
            operation = operations.Find(context.Request.Query["operation"], report);
            if (context.Request.Query.ContainsKey("operation") && operation is null)
            {
                error = "The operation is no longer tracked. Tiger may have restarted. Check the report or your GitHub gists before retrying publication.";
            }
            if (view.Length == 0 && !context.Request.Query.ContainsKey("operation"))
            {
                operation = operations.LatestEvaluation(report);
            }
            if (view == "runs")
            {
                runs = store!.Runs(report);
            }
            else if (view == "gist")
            {
                var snapshot = operation is { Kind: "gist" } ? new AnalysisLogContent(AnalysisLogState.Available, operation.Content)
                    : store!.Read(report, limit: PublicationLimit);
                if (context.Request.Query.ContainsKey("operation") && operation is not { Kind: "gist" })
                {
                    status = 409;
                    error = "This publication preview has expired or is invalid. Review a new snapshot before publishing.";
                }
                else if (snapshot.State != AnalysisLogState.Available || string.IsNullOrWhiteSpace(snapshot.Content) || snapshot.IsTruncated)
                {
                    status = 409;
                    error = snapshot.IsTruncated ? "This report exceeds the 1,000,000-character publication limit. No publication was accepted."
                        : "The current report is missing, empty or unreadable. No publication was accepted.";
                }
                else
                {
                    operation ??= operations.Preview(report, $"# Health Report — {report.Label}\n\n{snapshot.Content}");
                    content = new(AnalysisLogState.Available, operation.Content);
                    if (context.Request.Query["download"] == "1")
                    {
                        return Results.Text(operation.Content, "text/markdown; charset=utf-8");
                    }
                }
            }
            else
            {
                content = store!.Read(report, run, context.Request.Query["download"] == "1" ? null : AnalysisQueries.LogDisplayLimit);
                if (content.State != AnalysisLogState.Available)
                {
                    status = 404;
                }
                else if (context.Request.Query["download"] == "1")
                {
                    return Results.Text(content.Content, "text/markdown; charset=utf-8");
                }
            }
        }
        var tokens = antiforgery.GetAndStoreTokens(context);
        return new RazorComponentResult<HealthPage>(new Dictionary<string, object?>
        {
            [nameof(HealthPage.Reports)] = reports,
            [nameof(HealthPage.Report)] = report,
            [nameof(HealthPage.View)] = view,
            [nameof(HealthPage.Run)] = run,
            [nameof(HealthPage.Runs)] = runs,
            [nameof(HealthPage.Content)] = content,
            [nameof(HealthPage.Source)] = context.Request.Query["view"] == "source",
            [nameof(HealthPage.Operation)] = operation,
            [nameof(HealthPage.Error)] = error,
            [nameof(HealthPage.Unavailable)] = runtime is null || report is null ? null : Unavailable(runtime, report),
            [nameof(HealthPage.TokenField)] = tokens.FormFieldName,
            [nameof(HealthPage.Token)] = tokens.RequestToken,
        }) { StatusCode = status };
    }

    private static string? Unavailable(TigerRuntime runtime, HealthReport report) =>
        !runtime.Health.IsRunning ? "The health service is not running, so re-evaluation is unavailable."
        : report.EvaluationRepository is null ? "The saved folder cannot be mapped to one cached repository/pipeline combination. Re-evaluation is unavailable."
        : null;
}
