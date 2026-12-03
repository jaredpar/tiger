using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Tiger.Dashboard.Web;

/// <summary>
/// Baseline browser request protections for every <c>dashboard</c> response. See
/// docs/web-command-center.md "CP04 implementation notes" for the exact rules.
/// </summary>
internal static class RequestProtection
{
    public const string ContentSecurityPolicy = "default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

    // "same-origin" keeps the Origin header on same-origin form POSTs (a "no-referrer" policy
    // would turn it into "null") while sending no referrer to external sites.
    public const string ReferrerPolicy = "same-origin";

    public const string AllowedMethods = "GET, HEAD, POST";

    /// <summary>
    /// Host header values accepted for <paramref name="port"/>. Browsers omit the default
    /// port, so port 80 also accepts the bare host names.
    /// </summary>
    public static IReadOnlySet<string> GetAllowedHosts(int port)
    {
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { $"127.0.0.1:{port}", $"localhost:{port}" };
        if (port == 80)
        {
            hosts.Add("127.0.0.1");
            hosts.Add("localhost");
        }

        return hosts;
    }

    /// <summary>
    /// Adds the security response headers to every response, including errors and rejections.
    /// Headers are applied when the response starts so <c>Response.Clear()</c> cannot drop them.
    /// </summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.ContentSecurityPolicy = ContentSecurityPolicy;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = ReferrerPolicy;
            return Task.CompletedTask;
        });
        return next(context);
    });

    /// <summary>
    /// Rejects requests whose Host header is not an allowed loopback host (DNS rebinding) and
    /// methods other than GET, HEAD and POST.
    /// </summary>
    public static IApplicationBuilder UseHostAndMethodFiltering(this IApplicationBuilder app, int port)
    {
        var allowedHosts = GetAllowedHosts(port);
        return app.Use((context, next) =>
        {
            var hosts = port == 0 ? GetAllowedHosts(context.Connection.LocalPort) : allowedHosts;
            if (!hosts.Contains(context.Request.Host.Value ?? ""))
            {
                return RejectAsync(context, StatusCodes.Status400BadRequest, "invalid host\n");
            }

            var method = context.Request.Method;
            if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsPost(method))
            {
                context.Response.Headers.Allow = AllowedMethods;
                return RejectAsync(context, StatusCodes.Status405MethodNotAllowed, "method not allowed\n");
            }

            return next(context);
        });
    }

    /// <summary>
    /// Every POST must be same-origin and carry a valid antiforgery token, regardless of
    /// which endpoint (if any) handles it.
    /// </summary>
    public static IApplicationBuilder UseMutationProtection(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (HttpMethods.IsPost(context.Request.Method))
        {
            if (!IsSameOrigin(context.Request))
            {
                await RejectAsync(context, StatusCodes.Status403Forbidden, "cross-origin request rejected\n");
                return;
            }

            var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                await RejectAsync(context, StatusCodes.Status400BadRequest, "antiforgery token missing or invalid\n");
                return;
            }
        }

        await next(context);
    });

    /// <summary>
    /// Same-origin rule for mutations: at least one of <c>Sec-Fetch-Site</c> and <c>Origin</c>
    /// must be present, and every one present must indicate this origin
    /// (<c>Sec-Fetch-Site: same-origin</c>; <c>Origin</c> equal to <c>http://{Host}</c>).
    /// </summary>
    public static bool IsSameOrigin(HttpRequest request)
    {
        var fetchSite = request.Headers["Sec-Fetch-Site"];
        var origin = request.Headers.Origin;
        if (fetchSite.Count == 0 && origin.Count == 0)
        {
            return false;
        }

        if (fetchSite.Count > 0 && !(fetchSite.Count == 1 && fetchSite[0] == "same-origin"))
        {
            return false;
        }

        if (origin.Count > 0 && !(origin.Count == 1 && string.Equals(origin[0], $"http://{request.Host.Value}", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return true;
    }

    private static Task RejectAsync(HttpContext context, int statusCode, string message)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "text/plain; charset=utf-8";
        return context.Response.WriteAsync(message);
    }
}
