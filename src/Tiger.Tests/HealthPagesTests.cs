using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tiger.Dashboard.Web;
using Xunit;

namespace Tiger.Tests;

public partial class HealthPagesTests : IDisposable
{
    private const string Detail = "/health/dotnet_roslyn/roslyn_CI";
    private const string Run = "2026-12-01_10-00-00";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"tiger-health-{Guid.NewGuid():N}");
    private string ComboDirectory => Path.Combine(_directory, "health", "dotnet_roslyn", "roslyn_CI");
    private string StatePath => Path.Combine(ComboDirectory, "state.md");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    private async Task<WebApplication> StartAsync(bool seed = true, bool startHealth = false)
    {
        Directory.CreateDirectory(_directory);
        var context = new TigerContext(_directory, TigerEnvironment.CreateCredential(), null, new TigerConfig { Sources = [] });
        var app = ServeHost.Build(ServeHost.DefaultPort,
            _ => new TigerRuntime(context,
                lifecycle => startHealth && lifecycle.Name == "Health" ? lifecycle : lifecycle with { Start = () => { } }),
            web => web.UseTestServer());
        await app.StartAsync();
        if (seed)
        {
            Directory.CreateDirectory(ComboDirectory);
            File.WriteAllText(StatePath, "# Current\n\nThe **build** is failing.\n");
            File.WriteAllText(Path.Combine(ComboDirectory, Run + ".md"), "# Run\n\nHistorical *output*.\n");
            Runtime(app).Database.WithCommand(command =>
            {
                command.CommandText = """
                    INSERT INTO builds (organization, project, build_id, build_number, definition_name, definition_id,
                        status, result, source_branch, repository_name, finish_time, ingestion_status)
                    VALUES ('org', 'project', 1, '1', 'roslyn CI', 1, 'completed', 'failed', 'refs/heads/main',
                        'dotnet/roslyn', strftime('%Y-%m-%dT%H:%M:%fZ', 'now', '+1 minute'), 'complete');
                    """;
                command.ExecuteNonQuery();
            });
        }
        return app;
    }

    private static TigerRuntime Runtime(WebApplication app) => app.Services.GetRequiredService<TigerRuntimeHostedService>().Runtime!;
    private static HealthOperations Operations(WebApplication app) => app.Services.GetRequiredService<HealthOperations>();

    private static string Html(string value) => BetweenTagsRegex().Replace(value.ReplaceLineEndings("\n").Trim(), "");

    private static async Task<string> MainAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var main = body[body.IndexOf("<main>", StringComparison.Ordinal)..(body.IndexOf("</main>", StringComparison.Ordinal) + 7)];
        main = TokenRegex().Replace(main, "value=\"TOKEN\"");
        main = OperationRegex().Replace(main, "${prefix}OPERATION");
        return $"{(int)response.StatusCode}\n{Html(main)}";
    }

    private static string Page(string title, string body, bool detail = true) => Html($"""
        <main>
            <nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
                <li><a href="/">Tiger</a></li>
                {(detail ? """<li><a href="/health">Health</a></li><li><a href="/health/dotnet_roslyn/roslyn_CI">dotnet/roslyn / roslyn CI</a></li>""" : """<li aria-current="page">Health</li>""")}
            </ol></nav>
            <h1>{title}</h1>
            {body}
        </main>
        """);

    private const string Navigation = """
        <nav class="list-nav" aria-label="Health navigation"><a href="/health">All health reports</a>
            <a href="/health/dotnet_roslyn/roslyn_CI">Current report</a>
            <a href="/health/dotnet_roslyn/roslyn_CI/runs">View runs</a></nav>
        """;
    private const string RerunForm = """
        <form method="post" action="/health/dotnet_roslyn/roslyn_CI/rerun">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <button type="submit">Re-run health evaluation</button></form>
        """;
    private const string Actions = """
        <p class="notice">The health service is not running, so re-evaluation is unavailable.</p>
        <p><a href="/health/dotnet_roslyn/roslyn_CI/gist">Publish public gist</a></p>
        """;
    private const string CurrentDocument = """
        <p><a href="/health/dotnet_roslyn/roslyn_CI?download=1">Read full report</a></p>
        <nav class="list-nav" aria-label="Document view"><a href="/health/dotnet_roslyn/roslyn_CI?view=source">Source</a></nav>
        <div class="markdown"><h1>Current</h1>
        <p>The <strong>build</strong> is failing.</p>
        </div>
        """;

    [Fact]
    public async Task Index_Current_History_AndHistoricalSource_HaveCompleteViews()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        Assert.Equal("200\n" + Page("Health", """
            <ul><li><a href="/health/dotnet_roslyn/roslyn_CI">dotnet/roslyn / roslyn CI</a></li></ul>
            """, detail: false), await MainAsync(await client.GetAsync("/health")));
        Assert.Equal("200\n" + Page("dotnet/roslyn / roslyn CI", Navigation + Actions + CurrentDocument),
            await MainAsync(await client.GetAsync(Detail)));
        Assert.Equal("200\n" + Page("dotnet/roslyn / roslyn CI - Runs", Navigation + """
            <ol><li><a href="/health/dotnet_roslyn/roslyn_CI/runs/2026-12-01_10-00-00">2026-12-01 10-00-00</a></li></ol>
            """), await MainAsync(await client.GetAsync(Detail + "/runs")));
        Assert.Equal("200\n" + Page("dotnet/roslyn / roslyn CI - " + Run, Navigation + """
            <p><a href="/health/dotnet_roslyn/roslyn_CI/runs/2026-12-01_10-00-00?download=1">Read full report</a></p>
            <nav class="list-nav" aria-label="Document view"><a href="/health/dotnet_roslyn/roslyn_CI/runs/2026-12-01_10-00-00?view=rendered">Rendered</a></nav>
            <pre class="source"># Run&#xA;&#xA;Historical *output*.&#xA;</pre>
            """), await MainAsync(await client.GetAsync(Detail + "/runs/" + Run + "?view=source")));
        Assert.Equal("# Run\n\nHistorical *output*.\n", await client.GetStringAsync(Detail + "/runs/" + Run + "?download=1"));
    }

    [Fact]
    public async Task Empty_MissingState_RetainedAwayRun_AndUnknownReport_AreExplicit()
    {
        await using var app = await StartAsync(seed: false);
        var client = WebShellTests.CreateClient(app);
        Assert.Equal("200\n" + Page("Health", """
            <section class="state state-empty"><h2>No health reports yet</h2><p>Reports appear here after the health agent saves an evaluation. It checks every 15 minutes.</p></section>
            """, detail: false), await MainAsync(await client.GetAsync("/health")));
        Directory.CreateDirectory(ComboDirectory);
        Assert.Equal("404\n" + Page("dotnet/roslyn / roslyn CI", Navigation + """
            <section class="state state-not-found"><h2>Report file not available</h2><p>The current state file is missing. Historical runs may still be available.</p></section>
            """), await MainAsync(await client.GetAsync(Detail)));
        Assert.Equal("200\n" + Page("dotnet/roslyn / roslyn CI - Runs", Navigation + """
            <section class="state state-empty"><h2>No saved runs</h2><p>No historical logs are available for this report.</p></section>
            """), await MainAsync(await client.GetAsync(Detail + "/runs")));
        Assert.Equal("404\n" + Page("dotnet/roslyn / roslyn CI - " + Run, Navigation + """
            <section class="state state-not-found"><h2>Report file not available</h2><p>This historical log is missing. It may have been removed by retention (only the latest 10 runs are kept).</p></section>
            """), await MainAsync(await client.GetAsync(Detail + "/runs/" + Run)));
        Assert.Equal("404\n" + Page("Health", """
            <section class="state state-error"><h2>Health notice</h2><p>This health report was not found. Its files may have been removed.</p></section>
            """, detail: false), await MainAsync(await client.GetAsync("/health/unknown/report")));
    }

    [Fact]
    public async Task CurrentSource_EncodesHtml_AndLargeReportHasExplicitCap()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        File.WriteAllText(StatePath, "<script>bad</script>\n[bad](javascript:alert)\n");
        Assert.Equal("200\n" + Page("dotnet/roslyn / roslyn CI", Navigation + Actions + """
            <p><a href="/health/dotnet_roslyn/roslyn_CI?download=1">Read full report</a></p>
            <nav class="list-nav" aria-label="Document view"><a href="/health/dotnet_roslyn/roslyn_CI?view=rendered">Rendered</a></nav>
            <pre class="source">&lt;script&gt;bad&lt;/script&gt;&#xA;[bad](javascript:alert)&#xA;</pre>
            """), await MainAsync(await client.GetAsync(Detail + "?view=source")));
        Assert.Equal("200\n" + Page("dotnet/roslyn / roslyn CI", Navigation + Actions + """
            <p><a href="/health/dotnet_roslyn/roslyn_CI?download=1">Read full report</a></p>
            <nav class="list-nav" aria-label="Document view"><a href="/health/dotnet_roslyn/roslyn_CI?view=source">Source</a></nav>
            <div class="markdown"><p>&lt;script&gt;bad&lt;/script&gt;
            bad</p>
            </div>
            """), await MainAsync(await client.GetAsync(Detail)));
        File.WriteAllText(StatePath, new string('a', 10_000) + "TAIL");
        Assert.Equal("200\n" + Page("dotnet/roslyn / roslyn CI", Navigation + Actions + """
            <p><a href="/health/dotnet_roslyn/roslyn_CI?download=1">Read full report</a></p>
            <nav class="list-nav" aria-label="Document view"><a href="/health/dotnet_roslyn/roslyn_CI?view=rendered">Rendered</a></nav>
            <p class="notice" role="status">Only the first 10,000 characters are shown. Use the full report link to read the rest.</p>
            <pre class="source">
            """ + new string('a', 10_000) + "</pre>"), await MainAsync(await client.GetAsync(Detail + "?view=source")));
        Assert.Equal(new string('a', 10_000) + "TAIL", await client.GetStringAsync(Detail + "?download=1"));
    }

    private static async Task<(string Body, string Cookie)> GetFormAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        return (await response.Content.ReadAsStringAsync(), response.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
    }

    private static HttpRequestMessage Post(string path, (string Body, string Cookie) form, string? operation = null)
    {
        var token = HiddenTokenRegex().Match(form.Body).Groups["value"].Value;
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token,
                ["operation"] = operation ?? "",
            }),
        };
        request.Headers.Add("Cookie", form.Cookie);
        request.Headers.Add("Origin", "http://127.0.0.1:5199");
        return request;
    }

    [Fact]
    public async Task Rerun_JoinsScheduledWork_SurvivesNavigation_AndRetainsReport()
    {
        await using var app = await StartAsync(startHealth: true);
        var runtime = Runtime(app);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        runtime.Health.EvaluatorOverride = async (_, ct) =>
        {
            Interlocked.Increment(ref calls);
            entered.SetResult();
            await release.Task.WaitAsync(ct);
            return ("# Transcript", "# Response");
        };
        var scheduled = runtime.Health.AcceptEvaluation("dotnet/roslyn", "roslyn CI", scheduled: true);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var client = WebShellTests.CreateClient(app);
        var form = await GetFormAsync(client, Detail);
        var first = await client.SendAsync(Post(Detail + "/rerun", form));
        var second = await client.SendAsync(Post(Detail + "/rerun", form));
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        Assert.Equal(first.Headers.Location, second.Headers.Location);
        var id = first.Headers.Location!.OriginalString.Split('=')[1];
        await client.GetAsync("/health");
        Assert.Equal("200\n" + Page("dotnet/roslyn / roslyn CI", Navigation + """
            <section class="notice" role="status"><h2>Health evaluation: Running</h2>
                <p>Joined the active health evaluation; no additional evaluator was started. Reload to check progress.</p></section>
            """ + RerunForm + """
            <p><a href="/health/dotnet_roslyn/roslyn_CI/gist">Publish public gist</a></p>
            """ + CurrentDocument.Replace("?view=source", "?view=source&amp;operation=OPERATION")),
            await MainAsync(await client.GetAsync(Detail)));
        Assert.Equal(1, calls);
        release.SetResult();
        await Operations(app).WaitAsync(id).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(new HealthEvaluationResult(true, "Health evaluation completed."), await scheduled.Work);
        var report = new HealthReports(runtime).Find("dotnet_roslyn", "roslyn_CI")!;
        var result = Operations(app).Find(id, report)!;
        Assert.Equal("""
            Succeeded
            Health evaluation completed.
            """.ReplaceLineEndings("\n"), $"{result.State}\n{result.Message}");
        Assert.Equal("""
            > Generated: TIME | Window: 3 days

            # Response
            """.ReplaceLineEndings("\n"),
            GeneratedTimeRegex().Replace(runtime.Health.GetCurrentState("dotnet/roslyn", "roslyn CI")!, "TIME"));
    }

    [Fact]
    public async Task EvaluationFailures_DoNotClaimSuccess_OrErasePreviousState()
    {
        await using var app = await StartAsync(startHealth: true);
        var runtime = Runtime(app);
        runtime.Health.EvaluatorOverride = (_, _) => throw new InvalidOperationException("Controlled evaluator failure");
        var report = new HealthReports(runtime).List().Single();
        var operation = Operations(app).Evaluate(runtime, report);
        await Operations(app).WaitAsync(operation.Id);
        var result = Operations(app).Find(operation.Id, report)!;
        Assert.Equal("Failed\nControlled evaluator failure", $"{result.State}\n{result.Message}");
        Assert.Equal("# Current\n\nThe **build** is failing.\n", File.ReadAllText(StatePath));
        runtime.Health.EvaluatorOverride = (_, _) =>
            Task.FromCanceled<(string Transcript, string Response)>(new CancellationToken(canceled: true));
        Assert.Equal(new HealthEvaluationResult(false, "Health evaluation timed out or was canceled by the evaluator."),
            await runtime.Health.AcceptEvaluation("dotnet/roslyn", "roslyn CI").Work);
        runtime.Database.WithCommand(command =>
        {
            command.CommandText = "UPDATE builds SET ingestion_status = 'pending'";
            command.ExecuteNonQuery();
        });
        var notReady = await runtime.Health.AcceptEvaluation("dotnet/roslyn", "roslyn CI").Work;
        Assert.Equal(new HealthEvaluationResult(false, "Ingestion is not ready: no lookback window has at least 90% fully ingested builds."), notReady);
    }

    [Fact]
    public async Task ManualAndScheduledRequests_JoinInBothDirections_AndShutdownWaitsForThem()
    {
        await using var app = await StartAsync(startHealth: true);
        var health = Runtime(app).Health;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        health.EvaluatorOverride = async (_, ct) =>
        {
            Interlocked.Increment(ref calls);
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return ("unreachable", "unreachable");
        };
        var manual = health.AcceptEvaluation("dotnet/roslyn", "roslyn CI");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var scheduled = health.AcceptEvaluation("dotnet/roslyn", "roslyn CI", scheduled: true);
        Assert.Equal((true, false), (manual.IsNew, scheduled.IsNew));
        Assert.Equal(manual.Work, scheduled.Work);
        await health.StopAsync();
        Assert.Equal(new HealthEvaluationResult(false, "Health evaluation was interrupted by shutdown."), await manual.Work);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task StoppedServiceAndExpiredPublicationToken_RejectPostWithoutSideEffects()
    {
        await using var app = await StartAsync(startHealth: true);
        var runtime = Runtime(app);
        var client = WebShellTests.CreateClient(app);
        var form = await GetFormAsync(client, Detail);
        await runtime.Health.StopAsync();
        Assert.Equal("409\n" + Page("dotnet/roslyn / roslyn CI", """
            <section class="state state-error"><h2>Health notice</h2><p>The health service is not running, so re-evaluation is unavailable.</p></section>
            """ + Navigation + Actions + CurrentDocument),
            await MainAsync(await client.SendAsync(Post(Detail + "/rerun", form))));
        Assert.Equal("409\n" + Page("dotnet/roslyn / roslyn CI", """
            <section class="state state-error"><h2>Health notice</h2><p>This publication preview has expired or is invalid. Open Publish public gist to review a new snapshot.</p></section>
            """ + Navigation + Actions + CurrentDocument),
            await MainAsync(await client.SendAsync(Post(Detail + "/gist", form, "invalid"))));
        Assert.Equal("# Current\n\nThe **build** is failing.\n", File.ReadAllText(StatePath));
        Assert.Null(Operations(app).LatestEvaluation(new HealthReports(runtime).List().Single()));
    }

    [Fact]
    public async Task GistPreviewRefusesOversizeAndMissingFiles_WithoutPublication()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        File.WriteAllText(StatePath, new string('a', HealthWeb.PublicationLimit + 1));
        Assert.Equal("409\n" + Page("dotnet/roslyn / roslyn CI - Publish public gist", """
            <section class="state state-error"><h2>Health notice</h2><p>This report exceeds the 1,000,000-character publication limit. No publication was accepted.</p></section>
            """ + Navigation), await MainAsync(await client.GetAsync(Detail + "/gist")));
        File.Delete(StatePath);
        Assert.Equal("409\n" + Page("dotnet/roslyn / roslyn CI - Publish public gist", """
            <section class="state state-error"><h2>Health notice</h2><p>The current report is missing, empty or unreadable. No publication was accepted.</p></section>
            """ + Navigation), await MainAsync(await client.GetAsync(Detail + "/gist")));
    }

    [Fact]
    public async Task ConcurrentPublicationPreviews_ReuseActivePublication_EvenOnLaterReplay()
    {
        await using var app = await StartAsync();
        var operations = Operations(app);
        var report = new HealthReports(Runtime(app)).List().Single();
        var firstPreview = operations.Preview(report, "FIRST");
        var secondPreview = operations.Preview(report, "SECOND");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        operations.Publisher = async (_, ct) =>
        {
            Interlocked.Increment(ref calls);
            entered.SetResult();
            await release.Task.WaitAsync(ct);
            return "https://gist.github.com/test/123";
        };
        var first = operations.Publish(Runtime(app), firstPreview)!;
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = operations.Publish(Runtime(app), secondPreview)!;
        Assert.Equal(first.Id, second.ReusedOperationId);
        Assert.Equal("""
            Reused
            Another public gist publication is already active. This preview was not published; view the existing publication instead.
            """.ReplaceLineEndings("\n"), $"{second.State}\n{second.Message}");
        release.SetResult();
        await operations.WaitAsync(first.Id);
        var replay = operations.Publish(Runtime(app), secondPreview)!;
        Assert.Equal("Reused", replay.State);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task PublicGist_CancelPublishesNothing_ConfirmationPublishesExactSnapshotOnce()
    {
        await using var app = await StartAsync();
        var operations = Operations(app);
        var calls = 0;
        var published = "";
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        operations.Publisher = async (content, ct) =>
        {
            Interlocked.Increment(ref calls);
            published = content;
            await release.Task.WaitAsync(ct);
            return "https://gist.github.com/test/123";
        };
        var client = WebShellTests.CreateClient(app);
        var form = await GetFormAsync(client, Detail + "/gist");
        var id = HiddenOperationRegex().Match(form.Body).Groups["id"].Value;
        Assert.Equal("200\n" + Page("dotnet/roslyn / roslyn CI - Publish public gist", Navigation + """
            <section class="notice" role="status"><h2>Public gist: Preview</h2><p>Nothing has been published.</p></section>
            <h2>Publish public gist?</h2>
            <p>This creates a public GitHub gist using your gh CLI account. Anyone can read it. Review the exact snapshot below, including any sensitive report content.</p>
            <p>The previewed snapshot is published even if the current report changes. Leaving or canceling this page publishes nothing. Confirming once continues in the background if you leave.</p>
            <form method="post" action="/health/dotnet_roslyn/roslyn_CI/gist">
                <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
                <input type="hidden" name="operation" value="OPERATION" />
                <button type="submit">Publish public gist</button><a href="/health/dotnet_roslyn/roslyn_CI">Cancel</a></form>
            <p><a href="/health/dotnet_roslyn/roslyn_CI/gist?download=1&amp;operation=OPERATION">Read full report</a></p>
            <nav class="list-nav" aria-label="Document view"><a href="/health/dotnet_roslyn/roslyn_CI/gist?view=source&amp;operation=OPERATION">Source</a></nav>
            <div class="markdown"><h1>Health Report — dotnet/roslyn / roslyn CI</h1>
            <h1>Current</h1><p>The <strong>build</strong> is failing.</p></div>
            """), await MainAsync(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(form.Body) }));
        await client.GetAsync(Detail);
        Assert.Equal(0, calls);
        File.WriteAllText(StatePath, "NEW REPORT");
        const string snapshot = "# Health Report — dotnet/roslyn / roslyn CI\n\n# Current\n\nThe **build** is failing.\n";
        Assert.Equal(snapshot, await client.GetStringAsync(Detail + "/gist?download=1&operation=" + id));
        var first = await client.SendAsync(Post(Detail + "/gist", form, id));
        var second = await client.SendAsync(Post(Detail + "/gist", form, id));
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        Assert.Equal(first.Headers.Location, second.Headers.Location);
        await client.GetAsync("/health");
        release.SetResult();
        await operations.WaitAsync(id).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, calls);
        Assert.Equal(snapshot, published);
        var report = new HealthReports(Runtime(app)).List().Single();
        var result = operations.Find(id, report)!;
        Assert.Equal("""
            Succeeded
            Public gist published.
            https://gist.github.com/test/123
            """.ReplaceLineEndings("\n"), $"{result.State}\n{result.Message}\n{result.Url}");
        Assert.Equal("200\n" + Page("dotnet/roslyn / roslyn CI", Navigation + """
            <section class="notice" role="status"><h2>Public gist: Succeeded</h2><p>Public gist published.</p>
                <a href="https://gist.github.com/test/123" target="_blank" rel="noopener noreferrer">https://gist.github.com/test/123</a></section>
            """ + Actions + """
            <p><a href="/health/dotnet_roslyn/roslyn_CI?download=1">Read full report</a></p>
            <nav class="list-nav" aria-label="Document view"><a href="/health/dotnet_roslyn/roslyn_CI?view=source&amp;operation=OPERATION">Source</a></nav>
            <div class="markdown"><p>NEW REPORT</p></div>
            """), await MainAsync(await client.GetAsync(first.Headers.Location)));
        var replay = await client.SendAsync(Post(Detail + "/gist", form, id));
        Assert.Equal(first.Headers.Location, replay.Headers.Location);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(true, "Permission denied")]
    [InlineData(false, "GitHub did not return a valid HTTPS gist URL. Check your gists before retrying; publication may have succeeded.")]
    public async Task PublicationFailures_AreExplicit_AndReplaysNeverRetry(bool throws, string message)
    {
        await using var app = await StartAsync();
        var operations = Operations(app);
        var calls = 0;
        operations.Publisher = (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return throws ? Task.FromException<string>(new InvalidOperationException("Permission denied"))
                : Task.FromResult("javascript:alert(1)");
        };
        var report = new HealthReports(Runtime(app)).List().Single();
        var preview = operations.Preview(report, "SNAPSHOT");
        operations.Publish(Runtime(app), preview);
        await operations.WaitAsync(preview.Id);
        operations.Publish(Runtime(app), preview);
        var result = operations.Find(preview.Id, report)!;
        Assert.Equal($"Failed\n{message}\n", $"{result.State}\n{result.Message}\n{result.Url}");
        Assert.Equal(1, calls);
    }

    [GeneratedRegex(@"(?<=>)\s+(?=<)")]
    private static partial Regex BetweenTagsRegex();
    [GeneratedRegex(@"(?<=Generated: )\d{4}-\d{2}-\d{2} \d{2}:\d{2}")]
    private static partial Regex GeneratedTimeRegex();
    [GeneratedRegex("(?<=name=\"__RequestVerificationToken\" )value=\"[^\"]+\"")]
    private static partial Regex TokenRegex();
    [GeneratedRegex("(?<prefix>(?:operation=|name=\"operation\" value=\"))[a-f0-9]{32}")]
    private static partial Regex OperationRegex();
    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"(?<value>[^\"]+)\"")]
    private static partial Regex HiddenTokenRegex();
    [GeneratedRegex("name=\"operation\" value=\"(?<id>[a-f0-9]{32})\"")]
    private static partial Regex HiddenOperationRegex();
}
