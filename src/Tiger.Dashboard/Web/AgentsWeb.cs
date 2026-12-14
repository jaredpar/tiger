using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Tiger.Dashboard.Web.Components;

namespace Tiger.Dashboard.Web;

internal static class AgentsWeb
{
    private static readonly string[] ReadMethods = [HttpMethods.Get, HttpMethods.Head];
    private static readonly Lazy<byte[]> Script = new(() => WebShell.LoadResource("Tiger.Dashboard.Web.agents.js"));

    public static string PathFor(AgentTaskInfo task) => PathFor(task.Id!);

    public static string PathFor(string id) => "/agents/" + Uri.EscapeDataString(id);

    public static void MapAgents(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods("/agents.js", ReadMethods, () => Results.Bytes(Script.Value, "text/javascript; charset=utf-8"));
        endpoints.MapMethods("/agents", ReadMethods,
            (HttpContext context, TigerRuntimeHostedService host, AgentTasks tasks) => ShowAsync(context, host.Runtime, tasks));
        endpoints.MapMethods("/agents/{id}", ReadMethods,
            (string id, HttpContext context, TigerRuntimeHostedService host, AgentTasks tasks) => ShowAsync(context, host.Runtime, tasks, id));
        endpoints.MapMethods("/agents/{id}/logs", ReadMethods,
            (string id, HttpContext context, TigerRuntimeHostedService host, AgentTasks tasks) => ShowAsync(context, host.Runtime, tasks, id, logs: true));
        endpoints.MapMethods("/agents/{**rest}", ReadMethods,
            (HttpContext context) => WebShell.NotFound(context.Request.Path));
    }

    private static async Task<IResult> ShowAsync(HttpContext context, TigerRuntime? runtime, AgentTasks tasks, string? id = null, bool logs = false)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (id is not null && !AgentTasks.ValidId(id))
        {
            return WebShell.NotFound(context.Request.Path);
        }
        IReadOnlyList<AgentTaskInfo>? list = null;
        AgentTaskInfo? task = null;
        HashSet<string> tracked = [];
        string? content = null;
        string? error = null;
        var status = 200;
        if (runtime is null)
        {
            status = 503;
            error = "Tiger is still starting its background services. Refresh this page in a moment.";
        }
        else
        {
            try
            {
                if (id is null)
                {
                    list = await tasks.ListAsync(context.RequestAborted);
                }
                else
                {
                    task = await tasks.FindAsync(id, context.RequestAborted);
                    if (task is null)
                    {
                        status = 404;
                        error = "This agent task was not found. It may have been removed or may no longer be accessible.";
                    }
                    else if (logs)
                    {
                        content = await tasks.LogsAsync(task, context.RequestAborted);
                        if (context.Request.Query["download"] == "1")
                        {
                            return Results.Text(content, "text/plain; charset=utf-8");
                        }
                    }
                }
                tracked = runtime.Database.GetAgentTaskSessionIds();
            }
            catch (Exception ex) when (ex is InvalidOperationException or JsonException)
            {
                status = 502;
                error = ex is JsonException ? "gh returned invalid agent task data. Check your GitHub CLI version and agent-task support." : ex.Message;
                runtime.ServiceLog.Error("Agents", error);
            }
        }
        return new RazorComponentResult<AgentsPage>(new Dictionary<string, object?>
        {
            [nameof(AgentsPage.Tasks)] = list,
            [nameof(AgentsPage.Task)] = task,
            [nameof(AgentsPage.Tracked)] = tracked,
            [nameof(AgentsPage.Error)] = error,
            [nameof(AgentsPage.Status)] = status,
            [nameof(AgentsPage.Id)] = id,
            [nameof(AgentsPage.Logs)] = logs,
            [nameof(AgentsPage.Content)] = content,
            [nameof(AgentsPage.Source)] = context.Request.Query["view"] == "source",
            [nameof(AgentsPage.ShowAll)] = context.Request.Query["show"] == "all",
        }) { StatusCode = status };
    }
}
