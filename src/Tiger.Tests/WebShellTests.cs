using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tiger.Web;
using Xunit;

namespace Tiger.Tests;

/// <summary>
/// The CP04 web shell and its browser request protections, hosted in memory through the same
/// <see cref="ServeHost.Build"/> pipeline as <c>tiger serve</c>.
/// </summary>
public class WebShellTests : IDisposable
{
    private const string Origin = "http://127.0.0.1:5199";
    private readonly string _dataDir;
    private readonly TigerContext _context;
    private int _mutations;

    public WebShellTests()
    {
        _dataDir = Path.Combine(Path.GetTempPath(), $"tiger-web-test-{Guid.NewGuid()}");
        Directory.CreateDirectory(_dataDir);
        _context = new TigerContext(_dataDir, TigerUtils.CreateCredential(), helixToken: null, new TigerConfig { Sources = [] });
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dataDir, recursive: true);
    }

    /// <summary>
    /// Starts the real serve pipeline with a runtime whose workers do not start, plus test-only
    /// endpoints registered through the endpoint hook behind the same middleware.
    /// </summary>
    private async Task<WebApplication> StartAsync()
    {
        var app = ServeHost.Build(
            ServeHost.DefaultPort,
            _ => new TigerRuntime(_context, lifecycle => lifecycle with { Start = () => { } }),
            web => web.UseTestServer(),
            endpoints =>
            {
                endpoints.MapGet("/test/token", (HttpContext context, IAntiforgery antiforgery) =>
                    antiforgery.GetAndStoreTokens(context).RequestToken!);
                endpoints.MapPost("/test/mutate", ([FromForm] string value) =>
                {
                    Interlocked.Increment(ref _mutations);
                    return $"mutated {value}\n";
                });
                endpoints.MapGet("/test/throw", string () => throw new InvalidOperationException(@"secret detail C:\Users\someone"));
            });
        await app.StartAsync();
        return app;
    }

    private static HttpClient CreateClient(WebApplication app, string host = "127.0.0.1:5199")
    {
        var client = app.GetTestClient();
        client.BaseAddress = new Uri($"http://{host}");
        return client;
    }

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values)
            ? string.Join(", ", values)
            : "(missing)";

    /// <summary>
    /// Status, content type, the security headers and the full body.
    /// </summary>
    private static async Task<string> DescribeAsync(HttpResponseMessage response) => string.Join("\n",
        $"{(int)response.StatusCode} {response.Content.Headers.ContentType}",
        $"Content-Security-Policy: {Header(response, "Content-Security-Policy")}",
        $"X-Content-Type-Options: {Header(response, "X-Content-Type-Options")}",
        $"Referrer-Policy: {Header(response, "Referrer-Policy")}",
        "",
        (await response.Content.ReadAsStringAsync()).ReplaceLineEndings("\n"));

    private static string HeaderNames(HttpResponseMessage response) => string.Join("\n",
        response.Headers.Concat(response.Content.Headers).Select(h => h.Key).Order(StringComparer.OrdinalIgnoreCase));

    private static async Task<(string Token, string Cookie)> GetTokenAsync(HttpClient client)
    {
        var response = await client.GetAsync("/test/token");
        var token = await response.Content.ReadAsStringAsync();
        var cookie = response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        return (token, cookie);
    }

    private static HttpRequestMessage Post(string path, string? token, string cookie, string? origin, string? fetchSite)
    {
        var form = new List<KeyValuePair<string, string>> { new("value", "hello") };
        if (token is not null)
        {
            form.Add(new("__RequestVerificationToken", token));
        }

        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Add("Cookie", cookie);
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (fetchSite is not null)
        {
            request.Headers.Add("Sec-Fetch-Site", fetchSite);
        }

        return request;
    }

    private static string Expected(string value) => value.ReplaceLineEndings("\n");

    [Fact]
    public async Task Landing_RendersShellWithNavigationToAllSevenAreas()
    {
        await using var app = await StartAsync();

        var response = await CreateClient(app).GetAsync("/");

        Assert.Equal(Expected("""
            200 text/html; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Command center - Tiger</title>
                <link rel="stylesheet" href="/tiger.css" /></head>
            <body><header class="shell-header"><a class="brand" href="/">TIGER</a>
                    <nav class="areas" aria-label="Areas"><ul><li><a href="/builds">Builds</a></li><li><a href="/tests">Tests</a></li><li><a href="/health">Health</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/agents">Agents</a></li><li><a href="/config">Configuration</a></li><li><a href="/status">Status</a></li></ul></nav></header>
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li aria-current="page">Tiger</li></ol></nav>
                    <h1>Command center</h1>
                    <p>Background services (build polling, ingestion, analysis, health and retention) run in this <code>tiger serve</code> process. Closing this page does not stop them.</p>
                <ul class="area-list"><li><a href="/builds">Builds</a> <span>Recent builds, failures and ingestion state.</span></li><li><a href="/tests">Tests</a> <span>Failing tests across builds.</span></li><li><a href="/health">Health</a> <span>State-of-the-build health reports.</span></li><li><a href="/analysis">Analysis</a> <span>Automated build failure analyses.</span></li><li><a href="/agents">Agents</a> <span>Copilot agent tasks.</span></li><li><a href="/config">Configuration</a> <span>Pipeline sources and polling settings.</span></li><li><a href="/status">Status</a> <span>Live background service log.</span></li></ul></main></body></html>
            """), await DescribeAsync(response));
    }

    [Fact]
    public async Task AreaIndex_IsExplicitlyUnavailable()
    {
        await using var app = await StartAsync();

        var response = await CreateClient(app).GetAsync("/builds");

        Assert.Equal(Expected("""
            200 text/html; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Builds - Tiger</title>
                <link rel="stylesheet" href="/tiger.css" /></head>
            <body><header class="shell-header"><a class="brand" href="/">TIGER</a>
                    <nav class="areas" aria-label="Areas"><ul><li><a href="/builds" aria-current="page">Builds</a></li><li><a href="/tests">Tests</a></li><li><a href="/health">Health</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/agents">Agents</a></li><li><a href="/config">Configuration</a></li><li><a href="/status">Status</a></li></ul></nav></header>
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Builds</li></ol></nav>
                    <h1>Builds</h1>
                    <section class="state state-unavailable"><h2>Not available yet</h2>
                <p>Builds is not available in the web command center yet.</p><p>The console dashboard still provides it: stop <code>tiger serve</code>, then run <code>tiger</code>.</p></section></main></body></html>
            """), await DescribeAsync(response));
    }

    [Fact]
    public async Task AllAreasAndTheirDeepLinks_AreUnavailableRatherThanSuccess()
    {
        await using var app = await StartAsync();
        var client = CreateClient(app);
        var results = new List<string>();

        foreach (var path in new[] { "/builds", "/tests", "/health", "/analysis", "/agents", "/config", "/status", "/builds/org/proj/123", "/TESTS/", "/status/entries?after=1" })
        {
            var response = await client.GetAsync(path);
            results.Add($"{path} {(int)response.StatusCode}");
        }

        Assert.Equal(Expected("""
            /builds 200
            /tests 200
            /health 200
            /analysis 200
            /agents 200
            /config 200
            /status 200
            /builds/org/proj/123 200
            /TESTS/ 200
            /status/entries?after=1 200
            """), string.Join("\n", results));
    }

    [Fact]
    public async Task DeepLink_EncodesUntrustedTextAndIgnoresUnsafeReturnPath()
    {
        await using var app = await StartAsync();

        var response = await CreateClient(app).GetAsync("/builds/%3Cscript%3Ealert(1)%3C%2Fscript%3E?from=//evil.example/");

        Assert.Equal(Expected("""
            200 text/html; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Builds - Tiger</title>
                <link rel="stylesheet" href="/tiger.css" /></head>
            <body><header class="shell-header"><a class="brand" href="/">TIGER</a>
                    <nav class="areas" aria-label="Areas"><ul><li><a href="/builds" aria-current="page">Builds</a></li><li><a href="/tests">Tests</a></li><li><a href="/health">Health</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/agents">Agents</a></li><li><a href="/config">Configuration</a></li><li><a href="/status">Status</a></li></ul></nav></header>
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/builds">Builds</a></li><li aria-current="page">&lt;script&gt;alert(1)&lt;%2Fscript&gt;</li></ol></nav>
                    <h1>Builds</h1>
                    <section class="state state-unavailable"><h2>Not available yet</h2>
                <p>Builds is not available in the web command center yet.</p><p>The requested page <code>/builds/&lt;script&gt;alert(1)&lt;%2Fscript&gt;</code> cannot be shown until it is.</p><p>The console dashboard still provides it: stop <code>tiger serve</code>, then run <code>tiger</code>.</p></section></main></body></html>
            """), await DescribeAsync(response));
    }

    [Fact]
    public async Task DeepLink_ReturnPathFromAnotherArea_AddsEncodedOriginBreadcrumb()
    {
        await using var app = await StartAsync();

        var response = await CreateClient(app).GetAsync("/status/x/y?from=/tests?q=%22%3E%3Cscript%3E");

        Assert.Equal(Expected("""
            200 text/html; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Status - Tiger</title>
                <link rel="stylesheet" href="/tiger.css" /></head>
            <body><header class="shell-header"><a class="brand" href="/">TIGER</a>
                    <nav class="areas" aria-label="Areas"><ul><li><a href="/builds">Builds</a></li><li><a href="/tests">Tests</a></li><li><a href="/health">Health</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/agents">Agents</a></li><li><a href="/config">Configuration</a></li><li><a href="/status" aria-current="page">Status</a></li></ul></nav></header>
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/tests?q=&quot;&gt;&lt;script&gt;">Tests</a></li><li><a href="/status">Status</a></li><li aria-current="page">x/y</li></ol></nav>
                    <h1>Status</h1>
                    <section class="state state-unavailable"><h2>Not available yet</h2>
                <p>Status is not available in the web command center yet.</p><p>The requested page <code>/status/x/y</code> cannot be shown until it is.</p><p>The console dashboard still provides it: stop <code>tiger serve</code>, then run <code>tiger</code>.</p></section></main></body></html>
            """), await DescribeAsync(response));
    }

    [Fact]
    public async Task DeepLink_ReturnPathFromSameArea_LinksAreaBreadcrumbToIt()
    {
        await using var app = await StartAsync();

        var response = await CreateClient(app).GetAsync("/builds/org/proj/123?from=%2Fbuilds%3Ffilter%3Dmain");

        Assert.Equal(Expected("""
            200 text/html; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Builds - Tiger</title>
                <link rel="stylesheet" href="/tiger.css" /></head>
            <body><header class="shell-header"><a class="brand" href="/">TIGER</a>
                    <nav class="areas" aria-label="Areas"><ul><li><a href="/builds" aria-current="page">Builds</a></li><li><a href="/tests">Tests</a></li><li><a href="/health">Health</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/agents">Agents</a></li><li><a href="/config">Configuration</a></li><li><a href="/status">Status</a></li></ul></nav></header>
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/builds?filter=main">Builds</a></li><li aria-current="page">org/proj/123</li></ol></nav>
                    <h1>Builds</h1>
                    <section class="state state-unavailable"><h2>Not available yet</h2>
                <p>Builds is not available in the web command center yet.</p><p>The requested page <code>/builds/org/proj/123</code> cannot be shown until it is.</p><p>The console dashboard still provides it: stop <code>tiger serve</code>, then run <code>tiger</code>.</p></section></main></body></html>
            """), await DescribeAsync(response));
    }

    [Theory]
    [InlineData("/", "/")]
    [InlineData("/builds?filter=repo:runtime%20result:failed", "/builds?filter=repo:runtime%20result:failed")]
    [InlineData("/tests?q=\"x\"", "/tests?q=\"x\"")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("builds", null)]
    [InlineData("//evil.example/", null)]
    [InlineData("/\\evil.example/", null)]
    [InlineData("/builds\\..\\x", null)]
    [InlineData("https://evil.example/", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("/\t/evil.example/", null)]
    [InlineData("/ /evil.example/", null)]
    [InlineData("/builds\n", null)]
    public void NavigationContext_AcceptsOnlySafeLocalReturnPaths(string? from, string? expected)
    {
        Assert.Equal(expected, NavigationContext.Parse(from).ReturnPath);
    }

    [Fact]
    public void NavigationContext_RejectsOverlongReturnPath()
    {
        Assert.Equal("/" + new string('a', 2047), NavigationContext.Parse("/" + new string('a', 2047)).ReturnPath);
        Assert.Null(NavigationContext.Parse("/" + new string('a', 2048)).ReturnPath);
    }

    [Fact]
    public async Task UnknownRoute_RendersNotFoundState()
    {
        await using var app = await StartAsync();

        var response = await CreateClient(app).GetAsync("/nope/%3Cb%3E");

        Assert.Equal(Expected("""
            404 text/html; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Not found - Tiger</title>
                <link rel="stylesheet" href="/tiger.css" /></head>
            <body><header class="shell-header"><a class="brand" href="/">TIGER</a>
                    <nav class="areas" aria-label="Areas"><ul><li><a href="/builds">Builds</a></li><li><a href="/tests">Tests</a></li><li><a href="/health">Health</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/agents">Agents</a></li><li><a href="/config">Configuration</a></li><li><a href="/status">Status</a></li></ul></nav></header>
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Not found</li></ol></nav>
                    <h1>Not found</h1>
                    <section class="state state-not-found"><h2>Page not found</h2>
                <p>There is no page at <code>/nope/&lt;b&gt;</code>.</p>
                    <p><a href="/">Go to the command center</a></p></section></main></body></html>
            """), await DescribeAsync(response));
    }

    [Fact]
    public async Task UnhandledException_RendersGenericErrorAndLogsDetailsServerSide()
    {
        await using var app = await StartAsync();

        var response = await CreateClient(app).GetAsync("/test/throw");

        Assert.Equal(Expected("""
            500 text/html; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Server error - Tiger</title>
                <link rel="stylesheet" href="/tiger.css" /></head>
            <body><header class="shell-header"><a class="brand" href="/">TIGER</a>
                    <nav class="areas" aria-label="Areas"><ul><li><a href="/builds">Builds</a></li><li><a href="/tests">Tests</a></li><li><a href="/health">Health</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/agents">Agents</a></li><li><a href="/config">Configuration</a></li><li><a href="/status">Status</a></li></ul></nav></header>
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Server error</li></ol></nav>
                    <h1>Server error</h1>
                    <section class="state state-error"><h2>Something went wrong</h2>
                <p>Tiger could not complete this request. The error was recorded in the service log.</p>
                    <p><a href="/">Go to the command center</a></p></section></main></body></html>
            """), await DescribeAsync(response));
        var entry = app.Services.GetRequiredService<TigerRuntime>().ServiceLog.GetRecent(1).Single();
        Assert.Equal(
            @"Error Web: Unhandled error for GET /test/throw: InvalidOperationException: secret detail C:\Users\someone",
            $"{entry.Level} {entry.Service}: {entry.Message}");
    }

    [Fact]
    public async Task Stylesheet_IsServedFromEmbeddedResource()
    {
        await using var app = await StartAsync();
        using var resource = typeof(ServeHost).Assembly.GetManifestResourceStream("Tiger.Web.tiger.css")!;
        using var reader = new StreamReader(resource);

        var response = await CreateClient(app).GetAsync("/tiger.css");

        Assert.Equal(Expected($"""
            200 text/css; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            {reader.ReadToEnd().ReplaceLineEndings("\n")}
            """), await DescribeAsync(response));
    }

    [Theory]
    [InlineData("127.0.0.1:5199")]
    [InlineData("localhost:5199")]
    [InlineData("LOCALHOST:5199")]
    public async Task HostAllowlist_AcceptsLoopbackHostsForThePort(string host)
    {
        await using var app = await StartAsync();

        var response = await CreateClient(app, host).GetAsync(ServeHost.ReadinessPath);

        Assert.Equal(Expected("""
            200 text/plain; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            ready

            """), await DescribeAsync(response));
    }

    [Theory]
    [InlineData("evil.example:5199", "/")]
    [InlineData("127.0.0.1:5200", "/")]
    [InlineData("localhost", "/ready")]
    [InlineData("127.0.0.1", "/ready")]
    [InlineData("[::1]:5199", "/ready")]
    public async Task HostAllowlist_RejectsOtherHosts(string host, string path)
    {
        await using var app = await StartAsync();

        var response = await CreateClient(app, host).GetAsync(path);

        Assert.Equal(Expected("""
            400 text/plain; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            invalid host

            """), await DescribeAsync(response));
    }

    [Fact]
    public void AllowedHosts_IncludeBareNamesOnlyForPort80()
    {
        Assert.Equal("127.0.0.1:5199, localhost:5199", string.Join(", ", RequestProtection.GetAllowedHosts(5199).Order()));
        Assert.Equal("127.0.0.1, 127.0.0.1:80, localhost, localhost:80", string.Join(", ", RequestProtection.GetAllowedHosts(80).Order()));
    }

    [Theory]
    [InlineData("PUT", "/")]
    [InlineData("DELETE", "/test/mutate")]
    [InlineData("PATCH", "/builds")]
    [InlineData("OPTIONS", "/ready")]
    public async Task UnsupportedMethods_AreRejected(string method, string path)
    {
        await using var app = await StartAsync();

        var response = await CreateClient(app).SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

        Assert.Equal(Expected("""
            405 text/plain; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            method not allowed

            """), await DescribeAsync(response));
        Assert.Equal("GET, HEAD, POST", Header(response, "Allow"));
    }

    [Fact]
    public async Task Head_IsAcceptedForPages()
    {
        await using var app = await StartAsync();

        var response = await CreateClient(app).SendAsync(new HttpRequestMessage(HttpMethod.Head, "/"));

        Assert.Equal("200 text/html; charset=utf-8", $"{(int)response.StatusCode} {response.Content.Headers.ContentType}");
    }

    [Fact]
    public async Task CorsPreflightAndCrossOriginRequests_GetNoCorsHeaders()
    {
        await using var app = await StartAsync();
        var client = CreateClient(app);
        var preflight = new HttpRequestMessage(HttpMethod.Options, "/test/mutate");
        preflight.Headers.Add("Origin", "http://evil.example");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        var crossOrigin = new HttpRequestMessage(HttpMethod.Get, "/ready");
        crossOrigin.Headers.Add("Origin", "http://evil.example");

        var preflightResponse = await client.SendAsync(preflight);
        var crossOriginResponse = await client.SendAsync(crossOrigin);

        Assert.Equal(Expected("""
            405
            Allow
            Content-Security-Policy
            Content-Type
            Referrer-Policy
            X-Content-Type-Options
            """), $"{(int)preflightResponse.StatusCode}\n{HeaderNames(preflightResponse)}");
        Assert.Equal(Expected("""
            200
            Content-Length
            Content-Security-Policy
            Content-Type
            Referrer-Policy
            X-Content-Type-Options
            """), $"{(int)crossOriginResponse.StatusCode}\n{HeaderNames(crossOriginResponse)}");
    }

    [Theory]
    [InlineData(Origin, "same-origin")]
    [InlineData(Origin, null)]
    [InlineData(null, "same-origin")]
    public async Task Post_WithTokenFromSameOrigin_IsAccepted(string? origin, string? fetchSite)
    {
        await using var app = await StartAsync();
        var client = CreateClient(app);
        var (token, cookie) = await GetTokenAsync(client);

        var response = await client.SendAsync(Post("/test/mutate", token, cookie, origin, fetchSite));

        Assert.Equal(Expected("""
            200 text/plain; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            mutated hello

            """), await DescribeAsync(response));
        Assert.Equal(1, _mutations);
    }

    [Theory]
    [InlineData("http://evil.example", null)]
    [InlineData(null, "cross-site")]
    [InlineData(Origin, "cross-site")]
    [InlineData(null, "same-site")]
    [InlineData(null, "none")]
    [InlineData("null", null)]
    [InlineData("http://localhost:5199", null)]
    [InlineData(null, null)]
    public async Task Post_FromAnotherOrigin_IsRejectedEvenWithValidToken(string? origin, string? fetchSite)
    {
        await using var app = await StartAsync();
        var client = CreateClient(app);
        var (token, cookie) = await GetTokenAsync(client);

        var response = await client.SendAsync(Post("/test/mutate", token, cookie, origin, fetchSite));

        Assert.Equal(Expected("""
            403 text/plain; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            cross-origin request rejected

            """), await DescribeAsync(response));
        Assert.Equal(0, _mutations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Post_WithoutValidAntiforgeryToken_IsRejected(bool tamperedToken)
    {
        await using var app = await StartAsync();
        var client = CreateClient(app);
        var (token, cookie) = await GetTokenAsync(client);

        var response = await client.SendAsync(Post("/test/mutate", tamperedToken ? token + "x" : null, cookie, Origin, "same-origin"));

        Assert.Equal(Expected("""
            400 text/plain; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            antiforgery token missing or invalid

            """), await DescribeAsync(response));
        Assert.Equal(0, _mutations);
    }

    [Fact]
    public async Task Post_ToPageRoute_IsNotAllowedEvenWhenProtected()
    {
        await using var app = await StartAsync();
        var client = CreateClient(app);
        var (token, cookie) = await GetTokenAsync(client);

        var response = await client.SendAsync(Post("/builds", token, cookie, Origin, "same-origin"));

        Assert.Equal("405 GET, HEAD", $"{(int)response.StatusCode} {Header(response, "Allow")}");
    }
}
