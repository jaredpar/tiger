using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tiger.Dashboard.Web;
using Xunit;

namespace Tiger.Tests;

public class DiagnosticsPagesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"tiger-diagnostics-{Guid.NewGuid()}");
    private readonly TigerContext _context;

    public DiagnosticsPagesTests()
    {
        Directory.CreateDirectory(_directory);
        _context = new TigerContext(_directory, TigerEnvironment.CreateCredential(), null, new TigerConfig { Sources = [] });
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    private TigerRuntime CreateRuntime() => new(_context, lifecycle => lifecycle with { Start = () => { } });

    private async Task<WebApplication> StartAsync()
    {
        var app = ServeHost.Build(ServeHost.DefaultPort, _ => CreateRuntime(), web => web.UseTestServer());
        await app.StartAsync();
        Execute(app, TestFailurePagesTests.SeedSql);
        return app;
    }

    private static TigerDatabase Database(WebApplication app) =>
        app.Services.GetRequiredService<TigerRuntimeHostedService>().Runtime!.Database;

    private static void Execute(WebApplication app, string sql) => Database(app).WithCommand(cmd =>
    {
        cmd.CommandText = sql.ReplaceLineEndings("\n");
        cmd.ExecuteNonQuery();
    });

    private static async Task<(int Status, XElement Main)> ReadAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        var html = (await response.Content.ReadAsStringAsync()).ReplaceLineEndings("\n");
        return ((int)response.StatusCode, XElement.Parse(html[html.IndexOf("<main>", StringComparison.Ordinal)..(html.IndexOf("</main>", StringComparison.Ordinal) + 7)]));
    }

    private static XElement Section(XElement main, string label) =>
        main.Descendants("section").Single(element => (string?)element.Attribute("aria-label") == label);

    private static string Link(XElement main, string text) =>
        main.Descendants("a").Single(element => element.Value == text).Attribute("href")!.Value;

    private static string Html(string html) => XElement.Parse(html).ToString(SaveOptions.DisableFormatting);

    [Fact]
    public async Task Jobs_GroupRecordsAndFilterSeverityWithoutTruncatingMessages()
    {
        await using var app = await StartAsync();
        Execute(app, """
            INSERT INTO build_timeline_issues (organization, build_id, parent_name, record_name, record_type, issue_type, issue_message, log_url)
            VALUES ('alpha', 10, 'Windows', 'Run tests', 'Task', 'error', 'first <line>
            second & line', 'https://example.com/task'),
                   ('alpha', 10, 'Windows', 'Compile', 'Task', 'warning', 'warning text', NULL),
                   ('alpha', 10, 'Stage', 'Linux', 'Job', 'warning', 'job warning', NULL),
                   ('alpha', 10, NULL, 'Orphan task', 'Task', 'error', 'no parent', NULL),
                   ('beta', 10, 'Other organization', 'Task', 'Task', 'error', 'not this build', NULL);
            """);
        Assert.Equal("""
            Linux|Linux|warning|job warning
            Orphan task|Orphan task|error|no parent
            Windows|Compile|warning|warning text
            Windows|Run tests|error|first <line>
            second & line
            """.ReplaceLineEndings("\n"), string.Join("\n", BuildQueries.GetTimelineIssues(Database(app), "alpha", 10)
                .Select(issue => $"{issue.Job}|{issue.Record}|{issue.Type}|{issue.Message}")));

        var client = WebShellTests.CreateClient(app);
        var (status, page) = await ReadAsync(client, "/builds/alpha/public/10/jobs?from=%2Fbuilds%2Falpha%2Fpublic%2F10");
        Assert.Equal(200, status);
        Assert.Equal("/builds/alpha/public/10", Link(page, "Builds"));
        Assert.Equal(Html("""
            <section aria-label="Grouped timeline issues">
              <nav class="list-nav" aria-label="Timeline display">
                <a href="/builds/alpha/public/10/jobs?severity=all&amp;from=%2Fbuilds%2Falpha%2Fpublic%2F10">Show all severities</a>
                <a href="/builds/alpha/public/10/jobs?wrap=off&amp;from=%2Fbuilds%2Falpha%2Fpublic%2F10">Disable wrapping</a>
                <a href="/builds/alpha/public/10/jobs?issues=all&amp;from=%2Fbuilds%2Falpha%2Fpublic%2F10">Show all issues per job</a>
              </nav>
              <p>Showing errors only. 4 cached issues in total. Full messages are preserved; unwrapped messages scroll horizontally.</p>
              <h2 class="wrap">Orphan task</h2>
              <p>1 errors, 0 warnings; showing 1 of 1 matching issues (0 remaining).</p>
              <ol class="job-issues"><li><p class="wrap"><strong class="error-text">error</strong>: Orphan task</p>
                <pre class="diagnostic wrapped">no parent</pre></li></ol>
              <h2 class="wrap">Windows</h2>
              <p>1 errors, 1 warnings; showing 1 of 1 matching issues (0 remaining).</p>
              <ol class="job-issues"><li><p class="wrap"><strong class="error-text">error</strong>: Run tests</p>
                <pre class="diagnostic wrapped">first &lt;line&gt;
            second &amp; line</pre>
                <p><a href="https://example.com/task" target="_blank" rel="noopener noreferrer">Task log</a></p>
              </li></ol>
            </section>
            """), Html(Section(page, "Grouped timeline issues").ToString()));

        var (_, all) = await ReadAsync(client, Link(page, "Show all severities"));
        var (_, unwrapped) = await ReadAsync(client, Link(all, "Disable wrapping"));
        Assert.Equal("""
            Linux|job warning|diagnostic
            Orphan task|no parent|diagnostic
            Windows|warning text,first <line>
            second & line|diagnostic,diagnostic
            """.ReplaceLineEndings("\n"), string.Join("\n", Section(unwrapped, "Grouped timeline issues").Elements("h2")
                .Select(heading => $"{heading.Value}|{string.Join(",", heading.ElementsAfterSelf().First(e => e.Name == "ol").Descendants("pre").Select(e => e.Value))}|{string.Join(",", heading.ElementsAfterSelf().First(e => e.Name == "ol").Descendants("pre").Select(e => (string?)e.Attribute("class")))}")));
        Assert.Equal("/builds/alpha/public/10/jobs?severity=all&wrap=off&issues=all&from=%2Fbuilds%2Falpha%2Fpublic%2F10", Link(unwrapped, "Show all issues per job"));
    }

    [Fact]
    public async Task Jobs_RealTenIssueLimitAndExpansionKeepAllDisplayState()
    {
        await using var app = await StartAsync();
        Execute(app, """
            WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<12)
            INSERT INTO build_timeline_issues (organization, build_id, record_name, record_type, issue_type, issue_message)
            SELECT 'alpha', 10, 'Job', 'Job', 'error', printf('message %02d', i) FROM n;
            """);
        var client = WebShellTests.CreateClient(app);
        var (_, capped) = await ReadAsync(client, "/builds/alpha/public/10/jobs?wrap=off&from=%2Fbuilds%3Ffilter%3Drepo%253Aparser");
        var issues = Section(capped, "Grouped timeline issues");
        Assert.Equal("""
            message 01
            message 02
            message 03
            message 04
            message 05
            message 06
            message 07
            message 08
            message 09
            message 10
            """.ReplaceLineEndings("\n"), string.Join("\n", issues.Descendants("pre").Select(e => e.Value)));
        Assert.Equal("""
            Showing errors only. 12 cached issues in total. Full messages are preserved; unwrapped messages scroll horizontally.
            12 errors, 0 warnings; showing 10 of 12 matching issues (2 remaining).
            Show all 12 matching issues per job
            """.ReplaceLineEndings("\n"), string.Join("\n", issues.Elements("p").Select(e => e.Value)));
        var url = Link(capped, "Show all 12 matching issues per job");
        Assert.Equal("/builds/alpha/public/10/jobs?wrap=off&issues=all&from=%2Fbuilds%3Ffilter%3Drepo%253Aparser", url);
        var (_, expanded) = await ReadAsync(client, url);
        Assert.Equal("""
            message 01
            message 02
            message 03
            message 04
            message 05
            message 06
            message 07
            message 08
            message 09
            message 10
            message 11
            message 12
            """.ReplaceLineEndings("\n"), string.Join("\n", expanded.Descendants("pre").Select(e => e.Value)));
        Assert.Equal("/builds/alpha/public/10/jobs?wrap=off&from=%2Fbuilds%3Ffilter%3Drepo%253Aparser", Link(expanded, "Show first 10 per job"));
    }

    [Fact]
    public async Task Helix_BuildAndFailureEntriesShareDiagnosticsAndPreserveOrigins()
    {
        await using var app = await StartAsync();
        Execute(app, "UPDATE helix_work_items SET console_output_uri = 'https://example.com/cached-console';");
        var client = WebShellTests.CreateClient(app);
        const string buildUrl = "/builds/alpha/public/10?from=%2Fbuilds%3Ffilter%3Drepo%253Aparser";
        const string failureUrl = "/tests/failure/alpha/public/100/5?name=Helix.WorkItem&wrap=off&from=%2Fbuilds%2Falpha%2Fpublic%2F10";
        var (_, build) = await ReadAsync(client, buildUrl);
        var (status, fromBuild) = await ReadAsync(client, Link(build, "wi"));
        var (_, failure) = await ReadAsync(client, failureUrl);
        var (_, fromFailure) = await ReadAsync(client, Link(failure, "Work-item detail and files"));
        Assert.Equal(200, status);
        Assert.Equal(buildUrl, Link(fromBuild, "Builds"));
        // The failure model canonicalizes its query parameter order.
        Assert.Equal("/tests/failure/alpha/public/100/5?name=Helix.WorkItem&from=%2Fbuilds%2Falpha%2Fpublic%2F10&wrap=off",
            Link(fromFailure, "Tests"));
        var detail = Html("""
            <section class="helix-detail" aria-label="Helix work-item diagnostics">
              <section class="state state-error"><h2>Helix dead letter</h2>
                <p>Infrastructure failure, not a real test failure.</p></section>
              <dl class="fields">
                <dt>Job</dt><dd class="wrap">job</dd>
                <dt>Work item</dt><dd class="wrap">wi</dd>
                <dt>State</dt><dd>Finished</dd>
                <dt>Exit code</dt><dd class="error-text">123</dd>
              </dl>
              <p><a href="https://example.com/cached-console" target="_blank" rel="noopener noreferrer">Helix console log</a></p>
              <h4>Cached files</h4>
              <ul class="helix-files"><li class="wrap"><a href="https://example.com/log" target="_blank" rel="noopener noreferrer">console.log</a></li></ul>
            </section>
            """);
        Assert.Equal(Html($"""
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
              <li><a href="/">Tiger</a></li><li><a href="{buildUrl}">Builds</a></li><li aria-current="page">Helix work item</li>
            </ol></nav><h1>Helix work item</h1>{detail}</main>
            """), Html(fromBuild.ToString()));
        Assert.Equal(Html($"""
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
              <li><a href="/">Tiger</a></li><li><a href="/tests/failure/alpha/public/100/5?name=Helix.WorkItem&amp;from=%2Fbuilds%2Falpha%2Fpublic%2F10&amp;wrap=off">Tests</a></li><li aria-current="page">Helix work item</li>
            </ol></nav><h1>Helix work item</h1>{detail}</main>
            """), Html(fromFailure.ToString()));
        var embedded = new XElement(Section(failure, "Helix work-item diagnostics"));
        embedded.Elements("p").Single(e => e.Value == "Work-item detail and files").Remove();
        Assert.Equal(detail, Html(embedded.ToString()));
        Assert.Equal("https://example.com/cached-console", Link(build, "Helix console log"));
    }

    [Theory]
    [InlineData(null, null, """<p class="secondary">No cached files available. This does not imply the work item produced no files.</p>""")]
    [InlineData("[]", 0, """<p class="secondary">No cached files available. This does not imply the work item produced no files.</p>""")]
    [InlineData("not json", 1, """<p class="error-text">Cached file metadata is invalid. No file links can be shown.</p>""")]
    [InlineData("[null]", 1, """<p class="error-text">Cached file metadata is invalid. No file links can be shown.</p>""")]
    [InlineData("""[{"fileName":"<dump>","uri":"javascript:alert(1)"},{"fileName":"missing"},{"fileName":"dump.dmp","uri":"https://example.com/dump?x=1&y=2"}]""", -1, """
        <ul class="helix-files">
          <li class="wrap"><span>&lt;dump&gt; (link not available: missing or invalid URL)</span></li>
          <li class="wrap"><span>missing (link not available: missing or invalid URL)</span></li>
          <li class="wrap"><a href="https://example.com/dump?x=1&amp;y=2" target="_blank" rel="noopener noreferrer">dump.dmp</a></li>
        </ul>
        """)]
    public async Task Helix_ExplicitFileStatesExitCodesAndUnsafeConsoleFallback(string? files, int? exitCode, string expectedFiles)
    {
        await using var app = await StartAsync();
        Database(app).WithCommand(cmd =>
        {
            cmd.CommandText = """
                UPDATE helix_work_items SET files = @files, exit_code = @exit, is_deadletter = 0,
                    console_output_uri = 'javascript:alert(1)'
                """;
            cmd.Parameters.AddWithValue("@files", (object?)files ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@exit", (object?)exitCode ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        });
        var (status, page) = await ReadAsync(WebShellTests.CreateClient(app), "/helix/work-item?job=job&item=wi&from=https%3A%2F%2Fevil.example");
        Assert.Equal(200, status);
        Assert.Equal(Html("""
            <nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
              <li><a href="/">Tiger</a></li><li><a href="/builds">Builds</a></li><li aria-current="page">Helix work item</li>
            </ol></nav>
            """), Html(page.Descendants("nav").Single(e => (string?)e.Attribute("class") == "breadcrumbs").ToString()));
        var exitClass = exitCode is null ? "secondary" : exitCode == 0 ? "result-succeeded" : "error-text";
        Assert.Equal(Html($"""
            <section class="helix-detail" aria-label="Helix work-item diagnostics">
              <dl class="fields">
                <dt>Job</dt><dd class="wrap">job</dd>
                <dt>Work item</dt><dd class="wrap">wi</dd>
                <dt>State</dt><dd>Finished</dd>
                <dt>Exit code</dt><dd class="{exitClass}">{exitCode?.ToString() ?? "Not available"}</dd>
              </dl>
              <p><a href="https://helix.dot.net/api/2019-06-17/jobs/job/workitems/wi/console" target="_blank" rel="noopener noreferrer">Helix console log</a></p>
              <p class="error-text">Cached console URL is invalid; the standard Helix console endpoint is linked instead.</p>
              <h4>Cached files</h4>
              {expectedFiles}
            </section>
            """), Html(Section(page, "Helix work-item diagnostics").ToString()));
    }

    [Fact]
    public async Task Helix_MissingMetadataAndEncodedIdentitiesAreExplicit()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var (status, page) = await ReadAsync(client, "/helix/work-item?job=job%2F%3CT%3E&item=item%20%26%20name");
        Assert.Equal(404, status);
        Assert.Equal(Html("""
            <section class="helix-detail" aria-label="Helix work-item diagnostics">
              <p class="secondary">No cached Helix metadata available for this work item. It may not have been ingested or may have expired.</p>
              <dl class="fields">
                <dt>Job</dt><dd class="wrap">job/&lt;T&gt;</dd>
                <dt>Work item</dt><dd class="wrap">item &amp; name</dd>
                <dt>State</dt><dd>Not available</dd>
                <dt>Exit code</dt><dd class="secondary">Not available</dd>
              </dl>
              <p><a href="https://helix.dot.net/api/2019-06-17/jobs/job%2F%3CT%3E/workitems/item%20%26%20name/console" target="_blank" rel="noopener noreferrer">Helix console log</a></p>
              <h4>Cached files</h4>
              <p class="secondary">No cached files available. This does not imply the work item produced no files.</p>
            </section>
            """), Html(Section(page, "Helix work-item diagnostics").ToString()));

        Execute(app, "UPDATE test_results SET helix_work_item_name = NULL WHERE helix_job_name = 'job';");
        var (_, failure) = await ReadAsync(client, "/tests/failure?name=Helix.WorkItem");
        Assert.Equal(Html("""
            <section class="helix-detail" aria-label="Helix work-item diagnostics">
              <p class="secondary">No cached Helix metadata available for this work item. It may not have been ingested or may have expired.</p>
              <dl class="fields">
                <dt>Job</dt><dd class="wrap">job</dd>
                <dt>Work item</dt><dd class="wrap">Not available</dd>
                <dt>State</dt><dd>Not available</dd>
                <dt>Exit code</dt><dd class="secondary">Not available</dd>
              </dl>
              <p class="secondary">Work-item identity is missing; a console link is not available.</p>
              <h4>Cached files</h4>
              <p class="secondary">No cached files available. This does not imply the work item produced no files.</p>
            </section>
            """), Html(Section(failure, "Helix work-item diagnostics").ToString()));
        var (_, build) = await ReadAsync(client, "/builds/alpha/public/10");
        Assert.Equal("""
            Work-item identity not available
            Work-item identity is missing; a console link is not available.
            job
            -
            Not available
            """.ReplaceLineEndings("\n"), string.Join("\n", build.Descendants("table").Last().Descendants("td")
                .SelectMany(e => e.HasElements ? e.Elements().Select(child => child.Value) : [e.Value])));
    }

    [Fact]
    public async Task Helix_RealFifteenItemLimitExpandsAndDeduplicatesWithinTheSource()
    {
        await using var app = await StartAsync();
        Execute(app, """
            WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<16)
            INSERT INTO test_results (organization, project, run_id, result_id, test_case_title, outcome, helix_job_name, helix_work_item_name)
            SELECT 'beta', 'private', 100, i+10, 'Helix', 'Failed', 'other-job', printf('wi%02d', i) FROM n;
            INSERT INTO test_results (organization, project, run_id, result_id, test_case_title, outcome, helix_job_name, helix_work_item_name)
            VALUES ('beta', 'private', 100, 99, 'Duplicate', 'Failed', 'other-job', 'wi01');
            """);
        var client = WebShellTests.CreateClient(app);
        var (_, capped) = await ReadAsync(client, "/builds/beta/private/10");
        Assert.Equal("Showing 15 of 16 work items behind failed tests (1 remaining).",
            capped.Descendants("p").Single(e => e.Value.StartsWith("Showing 15", StringComparison.Ordinal)).Value);
        var (_, expanded) = await ReadAsync(client, Link(capped, "Show all work items"));
        Assert.Equal("Showing 16 of 16 work items behind failed tests (0 remaining).",
            expanded.Descendants("p").Single(e => e.Value.StartsWith("Showing 16", StringComparison.Ordinal)).Value);
        Assert.Equal("""
            wi01,wi02,wi03,wi04,wi05,wi06,wi07,wi08,wi09,wi10,wi11,wi12,wi13,wi14,wi15
            wi01,wi02,wi03,wi04,wi05,wi06,wi07,wi08,wi09,wi10,wi11,wi12,wi13,wi14,wi15,wi16
            """.ReplaceLineEndings("\n"), string.Join("\n", new[] { capped, expanded }.Select(main =>
                string.Join(",", main.Descendants("a").Where(a => a.Attribute("href")!.Value.StartsWith("/helix/", StringComparison.Ordinal)).Select(a => a.Value)))));
        var (_, detail) = await ReadAsync(client, Link(expanded, "wi16"));
        Assert.Equal("/builds/beta/private/10?helix=all", Link(detail, "Builds"));
        Assert.Equal("/builds/beta/private/10", Link(expanded, "Show first 15 work items"));
    }

    [Theory]
    [InlineData("/builds/alpha/wrong/10/jobs", 404, "Build not found", "This build is not in Tiger's cache. It may have been removed by retention, or it was never ingested.")]
    [InlineData("/builds/alpha/public/10/jobs", 200, "Timeline issues not available", "Ingestion is queued; failure details are not known yet.")]
    public async Task Jobs_MissingAndIncompleteBuildsNeverImplyNoIssues(string path, int expectedStatus, string heading, string message)
    {
        await using var app = await StartAsync();
        Execute(app, "UPDATE builds SET ingestion_status = 'pending';");
        var (status, main) = await ReadAsync(WebShellTests.CreateClient(app), path);
        Assert.Equal(expectedStatus, status);
        var kind = expectedStatus == 404 ? "not-found" : "not-ready";
        Assert.Equal(Html($"""<section class="state state-{kind}"><h2>{heading}</h2><p>{message}</p></section>"""),
            Html(main.Descendants("section").Single().ToString()));
    }

    [Fact]
    public async Task Jobs_MissingBuildPreservesOriginBreadcrumbWithoutBackLink()
    {
        await using var app = await StartAsync();
        var (status, page) = await ReadAsync(WebShellTests.CreateClient(app),
            "/builds/alpha/wrong/10/jobs?from=%2Fbuilds%2Falpha%2Fpublic%2F10");
        Assert.Equal(404, status);
        Assert.Equal(Html("""
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
              <li><a href="/">Tiger</a></li><li><a href="/builds/alpha/public/10">Builds</a></li><li aria-current="page">Jobs</li>
            </ol></nav><h1>Job timeline issues</h1>
              <section class="state state-not-found"><h2>Build not found</h2>
                <p>This build is not in Tiger's cache. It may have been removed by retention, or it was never ingested.</p>
              </section></main>
            """), Html(page.ToString()));
    }

    [Fact]
    public async Task Jobs_EmptyCacheAndSeverityEmptyAreDifferent()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var (_, empty) = await ReadAsync(client, "/builds/alpha/public/10/jobs");
        Assert.Equal("""
            Showing errors only. 0 cached issues in total. Full messages are preserved; unwrapped messages scroll horizontally.
            No timeline issues recorded for this build.
            """.ReplaceLineEndings("\n"), string.Join("\n", Section(empty, "Grouped timeline issues").Elements("p").Select(e => e.Value)));
        Execute(app, """
            INSERT INTO build_timeline_issues (organization, build_id, record_name, record_type, issue_type, issue_message)
            VALUES ('alpha', 10, 'Job', 'Job', 'warning', 'warning');
            """);
        var (_, filtered) = await ReadAsync(client, "/builds/alpha/public/10/jobs");
        Assert.Equal("""
            Showing errors only. 1 cached issues in total. Full messages are preserved; unwrapped messages scroll horizontally.
            No errors match the severity filter. Other cached issues are hidden; select Show all severities to see them.
            """.ReplaceLineEndings("\n"), string.Join("\n", Section(filtered, "Grouped timeline issues").Elements("p").Select(e => e.Value)));
    }

    [Fact]
    public async Task Startup_DiagnosticsAreNotReadyAndHeadIsReadOnly()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var app = ServeHost.Build(ServeHost.DefaultPort, _ =>
        {
            entered.Set();
            release.Wait();
            return CreateRuntime();
        }, web => web.UseTestServer());
        var start = Task.Run(() => app.StartAsync());
        try
        {
            entered.Wait();
            var client = WebShellTests.CreateClient(app);
            var (jobsStatus, jobs) = await ReadAsync(client, "/builds/alpha/public/10/jobs");
            var (helixStatus, helix) = await ReadAsync(client, "/helix/work-item?job=job&item=wi");
            Assert.Equal("""
                503
                503
                """.ReplaceLineEndings("\n"), $"{jobsStatus}\n{helixStatus}");
            Assert.Equal(Html("""
                <section class="state state-not-ready"><h2>Jobs not available yet</h2>
                  <p>Tiger is still starting its background services. Reload this page in a moment.</p></section>
                """), Html(jobs.Descendants("section").Single().ToString()));
            Assert.Equal(Html("""
                <section class="state state-not-ready"><h2>Helix not available yet</h2>
                  <p>Tiger is still starting its background services. Reload this page in a moment.</p></section>
                """), Html(helix.Descendants("section").Single().ToString()));
            release.Set();
            await start;
            Execute(app, TestFailurePagesTests.SeedSql);
            using var request = new HttpRequestMessage(HttpMethod.Head, "/helix/work-item?job=job&item=wi");
            using var response = await client.SendAsync(request);
            Assert.Equal(200, (int)response.StatusCode);
            Assert.Equal(0, app.Services.GetRequiredService<TigerRuntimeHostedService>().Runtime!.Ingestion.PriorityQueueLength);
        }
        finally
        {
            release.Set();
            await start;
            await app.DisposeAsync();
        }
    }
}
