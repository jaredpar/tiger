using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Tiger.Web.Components;

namespace Tiger.Web;

/// <summary>
/// Page routes of the web shell (NAV-1). Pages are Razor components rendered with static SSR
/// through minimal API endpoints, so each route states its HTTP methods and status code
/// explicitly.
/// </summary>
internal static class WebShell
{
    public const string StylesheetPath = "/tiger.css";
    public const string WebServiceName = "Web";

    private static readonly string[] PageMethods = [HttpMethods.Get, HttpMethods.Head];
    private static readonly Lazy<byte[]> Stylesheet = new(() => LoadResource("Tiger.Web.tiger.css"));

    public static void MapWebShell(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods("/", PageMethods, () => Page<LandingPage>(StatusCodes.Status200OK));
        endpoints.MapMethods(StylesheetPath, PageMethods, () => Results.Bytes(Stylesheet.Value, "text/css; charset=utf-8"));

        endpoints.MapStatus();
        endpoints.MapBuilds();
        endpoints.MapTests();
        endpoints.MapDiagnostics();
        endpoints.MapAnalysis();
        endpoints.MapHealth();
        endpoints.MapAgents();
        endpoints.MapAgentComposer();

        foreach (var area in WebAreas.All.Where(area => area != WebAreas.Status && area != WebAreas.Builds && area != WebAreas.Tests && area != WebAreas.Analysis && area != WebAreas.Health && area != WebAreas.Agents))
        {
            // Unfinished areas answer their index and every deep link beneath it with the same
            // explicit unavailable state; owning checkpoints replace these routes.
            endpoints.MapMethods($"{area.Path}/{{**rest}}", PageMethods, (HttpContext context, string? rest, [FromQuery(Name = NavigationContext.FromParameter)] string? from) =>
                Page<UnavailablePage>(StatusCodes.Status200OK, new()
                {
                    [nameof(UnavailablePage.Area)] = area,
                    [nameof(UnavailablePage.RequestedPath)] = string.IsNullOrEmpty(rest) ? null : context.Request.Path.Value,
                    [nameof(UnavailablePage.Detail)] = string.IsNullOrEmpty(rest) ? null : rest,
                    [nameof(UnavailablePage.Context)] = NavigationContext.Parse(from),
                }));
        }

        endpoints.MapMethods("/{**path}", PageMethods, (HttpContext context) => NotFound(context.Request.Path.Value ?? "/"))
            .Add(builder => ((RouteEndpointBuilder)builder).Order = int.MaxValue);
    }

    public static RazorComponentResult NotFound(string path) =>
        Page<NotFoundPage>(StatusCodes.Status404NotFound, new() { [nameof(NotFoundPage.Path)] = path });

    /// <summary>
    /// Renders the generic server error page for unhandled exceptions. Exception details are
    /// recorded in the service log, never sent to the browser.
    /// </summary>
    public static IApplicationBuilder UseServerErrorPage(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        try
        {
            await next(context);
        }
        catch (Exception ex) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
        {
            context.RequestServices.GetService<TigerRuntimeHostedService>()?.Runtime?.ServiceLog.Error(
                WebServiceName,
                $"Unhandled error for {context.Request.Method} {context.Request.Path}: {ex.GetType().Name}: {ex.Message}");
            context.Response.Clear();
            await Page<ErrorPage>(StatusCodes.Status500InternalServerError).ExecuteAsync(context);
        }
    });

    private static RazorComponentResult Page<TComponent>(int statusCode, Dictionary<string, object?>? parameters = null)
        where TComponent : Microsoft.AspNetCore.Components.IComponent =>
        new RazorComponentResult<TComponent>(parameters ?? []) { StatusCode = statusCode };

    internal static byte[] LoadResource(string name)
    {
        using var stream = typeof(WebShell).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded resource {name} is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
