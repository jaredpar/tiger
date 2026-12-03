using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tiger.Dashboard.Web;
using Xunit;

namespace Tiger.Tests;

/// <summary>
/// The CP06 Builds pages (BLD-1..3) hosted in memory through the same <see cref="ServeHost.Build"/>
/// pipeline as <c>dashboard</c>, with a runtime whose workers do not start (so prioritized
/// builds stay queued and can be counted).
/// </summary>
public class BuildPagesTests : IDisposable
{
    private readonly string _dataDir;
    private readonly TigerContext _context;
    private readonly ManualTimeProvider _time = new();

    public BuildPagesTests()
    {
        _dataDir = Path.Combine(Path.GetTempPath(), $"tiger-builds-test-{Guid.NewGuid()}");
        Directory.CreateDirectory(_dataDir);
        _context = new TigerContext(_dataDir, TigerEnvironment.CreateCredential(), helixToken: null, new TigerConfig { Sources = [] });
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dataDir, recursive: true);
    }

    private TigerRuntime CreateRuntime() =>
        new(_context, lifecycle => lifecycle with { Start = () => { } }, serviceLog: new ServiceLog(_time, "log-1"));

    private async Task<WebApplication> StartAsync()
    {
        var app = ServeHost.Build(
            ServeHost.DefaultPort,
            _ => CreateRuntime(),
            web => web.UseTestServer().ConfigureServices(services => services.AddSingleton<TimeProvider>(_time)));
        await app.StartAsync();
        return app;
    }

    private static TigerRuntime Runtime(WebApplication app) =>
        app.Services.GetRequiredService<TigerRuntimeHostedService>().Runtime!;

    private static void Execute(WebApplication app, string sql) =>
        Runtime(app).Database.WithCommand(cmd =>
        {
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        });

    /// <summary>
    /// Six builds covering every ingestion state, with failure details for build 101 and a
    /// pull request for build 102.
    /// </summary>
    private static void Seed(WebApplication app) => Execute(app, """
        INSERT INTO pull_requests (repository, pr_number, title, author, target_branch)
        VALUES ('dotnet/roslyn', 77, 'Fix <parser> crash', 'dev', 'main');

        INSERT INTO builds (organization, project, build_id, build_number, definition_name, definition_id,
            status, result, source_branch, repository_name, pr_number, finish_time, ingestion_status,
            ingestion_attempts, ingestion_last_error, ingestion_next_retry_time)
        VALUES
            ('dnceng', 'public', 101, '20260105.1', 'roslyn-CI', 10, 'completed', 'failed', 'refs/heads/main', 'dotnet/roslyn', NULL, '2026-01-05T10:00:00Z', 'complete', 1, NULL, NULL),
            ('dnceng', 'public', 102, '20260105.2', 'roslyn-PR', 11, 'completed', 'succeeded', 'refs/pull/77/merge', 'dotnet/roslyn', 77, '2026-01-05T09:00:00Z', 'pending', 0, NULL, NULL),
            ('dnceng', 'public', 103, '20260105.3', 'runtime-CI', 20, 'completed', 'failed', 'refs/heads/main', 'dotnet/runtime', NULL, '2026-01-05T08:00:00Z', 'running', 1, NULL, NULL),
            ('dnceng', 'public', 104, '20260105.4', 'runtime-CI', 20, 'completed', 'partiallySucceeded', 'refs/heads/release/10.0', 'dotnet/runtime', NULL, '2026-01-05T07:00:00Z', 'failed', 2, 'timeout talking to AzDO', '2026-01-05T12:00:00Z'),
            ('dnceng', 'public', 105, '20260105.5', 'roslyn-CI', 10, 'completed', 'canceled', 'refs/heads/main', 'dotnet/roslyn', NULL, '2026-01-05T06:00:00Z', 'complete', 0, NULL, NULL),
            ('dnceng', 'public', 106, '20260105.6', 'runtime-CI', 20, 'completed', 'failed', 'refs/heads/main', 'dotnet/runtime', NULL, '2026-01-05T05:00:00Z', 'abandoned', 5, 'boom', NULL);

        INSERT INTO test_runs (organization, project, build_id, run_id, run_name)
        VALUES ('dnceng', 'public', 101, 1010, 'Windows x64');

        INSERT INTO test_results (organization, project, run_id, result_id, test_case_title, outcome, error_message, helix_job_name, helix_work_item_name)
        VALUES
            ('dnceng', 'public', 1010, 1, 'ParserTests.Crash', 'Failed', 'Assert.Equal failed
        stack line', 'job-1', 'wi-parser'),
            ('dnceng', 'public', 1010, 2, 'ParserTests.Passes', 'Passed', NULL, NULL, NULL);

        INSERT INTO helix_work_items (job_name, work_item_name, state, exit_code, console_output_uri)
        VALUES ('job-1', 'wi-parser', 'Finished', 1, 'https://example.com/console');

        INSERT INTO build_timeline_issues (organization, build_id, record_name, record_type, parent_name, issue_type, issue_message)
        VALUES ('dnceng', 101, 'Run tests', 'Task', 'Build Windows', 'error', 'Tests failed');
        """);

    /// <summary>
    /// The status code and the complete <c>&lt;main&gt;</c> element. The surrounding shell is
    /// covered by <see cref="WebShellTests"/>.
    /// </summary>
    private static async Task<string> GetMainAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        var body = (await response.Content.ReadAsStringAsync()).ReplaceLineEndings("\n");
        var start = body.IndexOf("<main>", StringComparison.Ordinal);
        var end = body.IndexOf("</main>", StringComparison.Ordinal);
        var main = start < 0 || end < 0 ? body : body[start..(end + "</main>".Length)];
        return $"{(int)response.StatusCode}\n{main}";
    }

    private static string Expected(string value) => WebShellTests.Expected(value);

    [Fact]
    public async Task List_NoBuildsCached_ShowsEmptyState()
    {
        await using var app = await StartAsync();

        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/builds");

        Assert.Equal(Expected("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Builds</li></ol></nav>
                    <h1>Builds</h1>
                    <form class="filter-form" method="get" action="/builds" role="search"><label for="filter">Filter</label>
                        <input id="filter" name="filter" type="search" value="" placeholder="repo:roslyn def:ci result:failed" spellcheck="false" autocomplete="off" />
                        <button type="submit">Apply</button><a href="/builds/help?from=%2Fbuilds">Filter help</a></form>
                    <details class="filter-fields"><summary>Filter by field</summary>
                        <form method="get" action="/builds"><label>Repository <input name="repo" spellcheck="false" /></label>
                            <label>Pipeline <input name="def" spellcheck="false" /></label>
                            <label>Build ID <input name="id" spellcheck="false" /></label>
                            <label>Result
                                <select name="result"><option value="all" selected>All</option><option value="failed">Failed</option><option value="succeeded">Succeeded</option><option value="partiallySucceeded">Partially succeeded</option><option value="canceled">Canceled</option></select></label>
                            <label>Kind
                                <select name="kind"><option value="all" selected>All</option><option value="pr">Pull request</option><option value="ci">CI</option></select></label>
                            <label>Branch <input name="branch" spellcheck="false" /></label>
                            <label>PR <input name="pr" inputmode="numeric" /></label>
                            <button type="submit">Apply</button></form></details><section class="state state-empty"><h2>No builds ingested yet</h2>
                <p>Tiger has not cached any builds. The build poller adds builds from the configured sources as they finish; see <a href="/status">Status</a> for its progress.</p></section></main>
            """), actual);
    }

    [Fact]
    public async Task List_ShowsResultAndIngestionSeparately()
    {
        await using var app = await StartAsync();
        Seed(app);

        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/builds");

        Assert.Equal(Expected("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Builds</li></ol></nav>
                    <h1>Builds</h1>
                    <form class="filter-form" method="get" action="/builds" role="search"><label for="filter">Filter</label>
                        <input id="filter" name="filter" type="search" value="" placeholder="repo:roslyn def:ci result:failed" spellcheck="false" autocomplete="off" />
                        <button type="submit">Apply</button><a href="/builds/help?from=%2Fbuilds">Filter help</a></form>
                    <details class="filter-fields"><summary>Filter by field</summary>
                        <form method="get" action="/builds"><label>Repository <input name="repo" spellcheck="false" /></label>
                            <label>Pipeline <input name="def" spellcheck="false" /></label>
                            <label>Build ID <input name="id" spellcheck="false" /></label>
                            <label>Result
                                <select name="result"><option value="all" selected>All</option><option value="failed">Failed</option><option value="succeeded">Succeeded</option><option value="partiallySucceeded">Partially succeeded</option><option value="canceled">Canceled</option></select></label>
                            <label>Kind
                                <select name="kind"><option value="all" selected>All</option><option value="pr">Pull request</option><option value="ci">CI</option></select></label>
                            <label>Branch <input name="branch" spellcheck="false" /></label>
                            <label>PR <input name="pr" inputmode="numeric" /></label>
                            <button type="submit">Apply</button></form></details><p class="list-summary">Showing all 6 cached builds. Refresh the page to see newly ingested builds.</p>
                            <table class="data-table builds"><thead><tr><th scope="col">Build</th><th scope="col">Result</th>
                        <th scope="col">Pipeline</th>
                        <th scope="col">Branch / PR</th>
                        <th scope="col">Finished</th>
                        <th scope="col">Ingestion</th></tr></thead>
                <tbody><tr><td><a href="/builds/dnceng/public/101?from=%2Fbuilds">#101</a> <span class="secondary">20260105.1</span></td><td><span class="result result-failed">Failed</span></td>
                            <td>roslyn-CI</td>
                            <td>main</td>
                            <td><time datetime="2026-01-05T10:00:00Z">2026-01-05 02:00</time></td>
                            <td><span class="ingestion ingestion-complete">Ingested</span></td></tr><tr><td><a href="/builds/dnceng/public/102?from=%2Fbuilds">#102</a> <span class="secondary">20260105.2</span></td><td><span class="result result-succeeded">Succeeded</span></td>
                            <td>roslyn-PR</td>
                            <td>PR #77</td>
                            <td><time datetime="2026-01-05T09:00:00Z">2026-01-05 01:00</time></td>
                            <td><span class="ingestion ingestion-pending">Queued</span></td></tr><tr><td><a href="/builds/dnceng/public/103?from=%2Fbuilds">#103</a> <span class="secondary">20260105.3</span></td><td><span class="result result-failed">Failed</span></td>
                            <td>runtime-CI</td>
                            <td>main</td>
                            <td><time datetime="2026-01-05T08:00:00Z">2026-01-05 00:00</time></td>
                            <td><span class="ingestion ingestion-running">Ingesting</span></td></tr><tr><td><a href="/builds/dnceng/public/104?from=%2Fbuilds">#104</a> <span class="secondary">20260105.4</span></td><td><span class="result result-partial">Partially succeeded</span></td>
                            <td>runtime-CI</td>
                            <td>release/10.0</td>
                            <td><time datetime="2026-01-05T07:00:00Z">2026-01-04 23:00</time></td>
                            <td><span class="ingestion ingestion-failed">Retrying</span></td></tr><tr><td><a href="/builds/dnceng/public/105?from=%2Fbuilds">#105</a> <span class="secondary">20260105.5</span></td><td><span class="result">Canceled</span></td>
                            <td>roslyn-CI</td>
                            <td>main</td>
                            <td><time datetime="2026-01-05T06:00:00Z">2026-01-04 22:00</time></td>
                            <td><span class="ingestion ingestion-complete">Ingested</span></td></tr><tr><td><a href="/builds/dnceng/public/106?from=%2Fbuilds">#106</a> <span class="secondary">20260105.6</span></td><td><span class="result result-failed">Failed</span></td>
                            <td>runtime-CI</td>
                            <td>main</td>
                            <td><time datetime="2026-01-05T05:00:00Z">2026-01-04 21:00</time></td>
                            <td><span class="ingestion ingestion-abandoned">Abandoned</span></td></tr></tbody></table></main>
            """), actual);
    }

    [Fact]
    public async Task List_Filtered_RoundTripsFilterAndCarriesListContext()
    {
        await using var app = await StartAsync();
        Seed(app);

        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/builds?filter=result:failed%20repo:roslyn%20bogus%20pr:x");

        Assert.Equal(Expected("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Builds</li></ol></nav>
                    <h1>Builds</h1>
                    <form class="filter-form" method="get" action="/builds" role="search"><label for="filter">Filter</label>
                        <input id="filter" name="filter" type="search" value="result:failed repo:roslyn bogus pr:x" placeholder="repo:roslyn def:ci result:failed" spellcheck="false" autocomplete="off" />
                        <button type="submit">Apply</button><a href="/builds">Clear</a><a href="/builds/help?from=%2Fbuilds%3Ffilter%3Drepo%253Aroslyn%2520result%253Afailed">Filter help</a></form>
                    <details class="filter-fields"><summary>Filter by field</summary>
                        <form method="get" action="/builds"><label>Repository <input name="repo" value="roslyn" spellcheck="false" /></label>
                            <label>Pipeline <input name="def" spellcheck="false" /></label>
                            <label>Build ID <input name="id" spellcheck="false" /></label>
                            <label>Result
                                <select name="result"><option value="all">All</option><option value="failed" selected>Failed</option><option value="succeeded">Succeeded</option><option value="partiallySucceeded">Partially succeeded</option><option value="canceled">Canceled</option></select></label>
                            <label>Kind
                                <select name="kind"><option value="all" selected>All</option><option value="pr">Pull request</option><option value="ci">CI</option></select></label>
                            <label>Branch <input name="branch" spellcheck="false" /></label>
                            <label>PR <input name="pr" inputmode="numeric" /></label>
                            <button type="submit">Apply</button></form></details><p class="filter-ignored">Ignored filter terms: <code>bogus</code>, <code>pr:x</code>. <a href="/builds/help?from=%2Fbuilds%3Ffilter%3Drepo%253Aroslyn%2520result%253Afailed">See filter help.</a></p><p class="list-summary">Showing the only matching cached build. Refresh the page to see newly ingested builds.</p>
                            <table class="data-table builds"><thead><tr><th scope="col">Build</th><th scope="col">Result</th>
                        <th scope="col">Pipeline</th>
                        <th scope="col">Branch / PR</th>
                        <th scope="col">Finished</th>
                        <th scope="col">Ingestion</th></tr></thead>
                <tbody><tr><td><a href="/builds/dnceng/public/101?from=%2Fbuilds%3Ffilter%3Drepo%253Aroslyn%2520result%253Afailed">#101</a> <span class="secondary">20260105.1</span></td><td><span class="result result-failed">Failed</span></td>
                            <td>roslyn-CI</td>
                            <td>main</td>
                            <td><time datetime="2026-01-05T10:00:00Z">2026-01-05 02:00</time></td>
                            <td><span class="ingestion ingestion-complete">Ingested</span></td></tr></tbody></table></main>
            """), actual);
    }

    [Fact]
    public async Task List_FilterMatchesNothing_ShowsFilteredEmptyState()
    {
        await using var app = await StartAsync();
        Seed(app);

        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/builds?filter=repo:nothing");

        Assert.Equal(Expected("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Builds</li></ol></nav>
                    <h1>Builds</h1>
                    <form class="filter-form" method="get" action="/builds" role="search"><label for="filter">Filter</label>
                        <input id="filter" name="filter" type="search" value="repo:nothing" placeholder="repo:roslyn def:ci result:failed" spellcheck="false" autocomplete="off" />
                        <button type="submit">Apply</button><a href="/builds">Clear</a><a href="/builds/help?from=%2Fbuilds%3Ffilter%3Drepo%253Anothing">Filter help</a></form>
                    <details class="filter-fields"><summary>Filter by field</summary>
                        <form method="get" action="/builds"><label>Repository <input name="repo" value="nothing" spellcheck="false" /></label>
                            <label>Pipeline <input name="def" spellcheck="false" /></label>
                            <label>Build ID <input name="id" spellcheck="false" /></label>
                            <label>Result
                                <select name="result"><option value="all" selected>All</option><option value="failed">Failed</option><option value="succeeded">Succeeded</option><option value="partiallySucceeded">Partially succeeded</option><option value="canceled">Canceled</option></select></label>
                            <label>Kind
                                <select name="kind"><option value="all" selected>All</option><option value="pr">Pull request</option><option value="ci">CI</option></select></label>
                            <label>Branch <input name="branch" spellcheck="false" /></label>
                            <label>PR <input name="pr" inputmode="numeric" /></label>
                            <button type="submit">Apply</button></form></details><section class="state state-empty"><h2>No builds match this filter</h2>
                <p>No cached build matches <code>repo:nothing</code>. <a href="/builds">Clear the filter</a> to see all builds.</p></section></main>
            """), actual);
    }

    [Fact]
    public async Task List_FieldForm_RedirectsToCanonicalFilterUrl()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var results = new List<string>();

        foreach (var path in new[]
        {
            "/builds?repo=roslyn&def=&id=&result=failed&kind=all&branch=&pr=77",
            "/builds?repo=&def=&id=&result=all&kind=all&branch=&pr=",
            "/builds?repo=dotnet/*!&kind=pr",
        })
        {
            var response = await client.GetAsync(path);
            results.Add($"{(int)response.StatusCode} {response.Headers.Location}");
        }

        Assert.Equal(Expected("""
            302 /builds?filter=repo%3Aroslyn%20result%3Afailed%20pr%3A77
            302 /builds
            302 /builds?filter=repo%3Adotnet%2F%2A%21%20kind%3Apr
            """), string.Join("\n", results));
    }

    [Fact]
    public async Task List_FieldFormWithSpaces_IsRejected()
    {
        await using var app = await StartAsync();

        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/builds?repo=dotnet%20roslyn&pr=");

        Assert.Equal(Expected("""
            400
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Builds</li></ol></nav>
                    <h1>Builds</h1>
                    <form class="filter-form" method="get" action="/builds" role="search"><label for="filter">Filter</label>
                        <input id="filter" name="filter" type="search" value="" placeholder="repo:roslyn def:ci result:failed" spellcheck="false" autocomplete="off" />
                        <button type="submit">Apply</button><a href="/builds">Clear</a><a href="/builds/help?from=%2Fbuilds">Filter help</a></form>
                    <details class="filter-fields" open><summary>Filter by field</summary>
                        <form method="get" action="/builds"><label>Repository <input name="repo" spellcheck="false" /></label>
                            <label>Pipeline <input name="def" spellcheck="false" /></label>
                            <label>Build ID <input name="id" spellcheck="false" /></label>
                            <label>Result
                                <select name="result"><option value="all" selected>All</option><option value="failed">Failed</option><option value="succeeded">Succeeded</option><option value="partiallySucceeded">Partially succeeded</option><option value="canceled">Canceled</option></select></label>
                            <label>Kind
                                <select name="kind"><option value="all" selected>All</option><option value="pr">Pull request</option><option value="ci">CI</option></select></label>
                            <label>Branch <input name="branch" spellcheck="false" /></label>
                            <label>PR <input name="pr" inputmode="numeric" /></label>
                            <button type="submit">Apply</button></form></details><section class="state state-error"><h2>Filter not applied</h2>
                <p>The repo value cannot contain spaces.</p></section></main>
            """), actual);
    }

    [Fact]
    public async Task Help_BreadcrumbLinksToOriginatingList()
    {
        await using var app = await StartAsync();

        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/builds/help?from=%2Fbuilds%3Ffilter%3Drepo%253Aroslyn");

        Assert.Equal(Expected("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/builds?filter=repo%3Aroslyn">Builds</a></li><li aria-current="page">Filter help</li></ol></nav>
                    <h1>Build filter help</h1>
                    <section class="help"><h2>Filter expression</h2>
                    <p>Type terms such as <code>repo:roslyn def:ci</code> into the Filter box. Terms are separated by spaces and combine with AND.</p>

                    <h2>Matching</h2>
                    <p>By default a value matches anywhere in the field (contains). Use <code>*</code> as a wildcard:</p>
                    <ul><li><code>ros</code> matches <code>dotnet/roslyn</code>, <code>roslyn-CI</code> and so on.</li>
                        <li><code>dotnet/*</code> matches <code>dotnet/roslyn</code> and <code>dotnet/runtime</code>.</li>
                        <li><code>*-CI</code> matches pipeline names ending in <code>-CI</code>.</li></ul>
                    <p>Append <code>!</code> for an exact match: <code>dotnet/roslyn!</code> matches exactly <code>dotnet/roslyn</code>.</p>

                    <h2>Fields</h2>
                    <table class="data-table"><thead><tr><th scope="col">Prefix</th><th scope="col">Matches</th></tr></thead>
                        <tbody><tr><td><code>repo:</code></td><td>Repository name</td></tr>
                            <tr><td><code>def:</code></td><td>Definition (pipeline) name</td></tr>
                            <tr><td><code>id:</code></td><td>Build ID</td></tr>
                            <tr><td><code>result:</code></td><td>Outcome: <code>failed</code>, <code>succeeded</code>, <code>partiallySucceeded</code></td></tr>
                            <tr><td><code>kind:</code></td><td>Build kind: <code>pr</code> or <code>ci</code></td></tr>
                            <tr><td><code>branch:</code></td><td>Source branch</td></tr>
                            <tr><td><code>pr:</code></td><td>Pull request number</td></tr></tbody></table>
                    <p>Terms with an unknown prefix, and non-numeric <code>pr:</code> values, are ignored and listed above the results.</p>
                    <p>The filter is part of the page address, so a filtered list can be bookmarked or shared. It does not change the another process's saved filter.</p></section></main>
            """), actual);
    }

    [Fact]
    public async Task Detail_CompleteBuild_ShowsFailuresAndListNavigation()
    {
        await using var app = await StartAsync();
        Seed(app);

        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/builds/dnceng/public/101?from=%2Fbuilds%3Ffilter%3Drepo%253Aroslyn");

        Assert.Equal(Expected("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/builds?filter=repo%3Aroslyn">Builds</a></li><li aria-current="page">#101</li></ol></nav>
                    <h1>Build #101</h1>
                    <nav class="list-nav build-nav" aria-label="Build list navigation"><button class="build-nav-button" type="button" disabled="disabled" aria-label="Previous build" title="Previous build"><span class="build-nav-chevron previous" aria-hidden="true"></span></button><span class="build-nav-position">1 of 3</span><a class="build-nav-button" href="/builds/dnceng/public/102?from=%2Fbuilds%3Ffilter%3Drepo%253Aroslyn" rel="next" aria-label="Next build" title="Next build"><span class="build-nav-chevron" aria-hidden="true"></span></a></nav>
                    <section class="build-overview" aria-label="Build overview"><dl class="fields"><dt>Build</dt>
                    <dd><a href="https://dev.azure.com/dnceng/public/_build/results?buildId=101" rel="noopener noreferrer" target="_blank">#101</a> <span class="secondary">20260105.1</span></dd>
                    <dt>Result</dt>
                    <dd><span class="result result-failed">Failed</span></dd>
                    <dt>Ingestion</dt>
                    <dd><span class="ingestion ingestion-complete">Ingested</span></dd><dt>Pipeline</dt>
                    <dd>roslyn-CI <span class="secondary">definition 10</span></dd>
                    <dt>Organization / project</dt>
                    <dd><a href="https://dev.azure.com/dnceng" rel="noopener noreferrer" target="_blank">dnceng</a> / <a href="https://dev.azure.com/dnceng/public" rel="noopener noreferrer" target="_blank">public</a></dd>
                    <dt>Repository</dt>
                    <dd>dotnet/roslyn</dd>
                    <dt>Branch</dt>
                    <dd>main</dd><dt>Finished</dt>
                    <dd><time datetime="2026-01-05T10:00:00Z">2026-01-05 02:00</time></dd></dl></section>

            <section class="build-failures" aria-labelledby="failures-heading"><h2 id="failures-heading">Failure summary</h2><h3>Failed jobs</h3><ul><li>Build Windows</li></ul><h3>Failed tests</h3><p>1 failed test.</p><h4>Windows x64 (run 1010)</h4>
                        <table class="data-table"><thead><tr><th scope="col">Test</th><th scope="col">Error</th></tr></thead>
                            <tbody><tr><td class="wrap"><a href="/tests/failure/dnceng/public/1010/1?name=ParserTests.Crash&amp;from=%2Fbuilds%2Fdnceng%2Fpublic%2F101%3Ffrom%3D%252Fbuilds%253Ffilter%253Drepo%25253Aroslyn">ParserTests.Crash</a></td>
                                        <td class="wrap error-text">Assert.Equal failed</td></tr></tbody></table><h3>Helix work items</h3><p>Showing 1 of 1 work items behind failed tests (0 remaining).</p><table class="data-table"><thead><tr><th scope="col">Work item</th><th scope="col">Job</th><th scope="col">State</th><th scope="col">Exit code</th></tr></thead>
                            <tbody><tr><td><a href="/helix/work-item?job=job-1&amp;item=wi-parser&amp;from=%2Fbuilds%2Fdnceng%2Fpublic%2F101%3Ffrom%3D%252Fbuilds%253Ffilter%253Drepo%25253Aroslyn">wi-parser</a><p><a href="https://example.com/console" target="_blank" rel="noopener noreferrer">Helix console log</a></p></td>
                                        <td class="mono">job-1</td>
                                        <td>Finished</td>
                                        <td class="error-text">1</td></tr></tbody></table></section>

            <section class="build-sections" aria-labelledby="sections-heading"><h2 id="sections-heading">Diagnostics</h2>
                <p><a href="/builds/dnceng/public/101/jobs?from=%2Fbuilds%2Fdnceng%2Fpublic%2F101%3Ffrom%3D%252Fbuilds%253Ffilter%253Drepo%25253Aroslyn">Job timeline issues</a></p>
                <p>Open a Helix work item above for its diagnostics, console and cached file links.</p><section class="analysis" aria-labelledby="analysis-heading"><h3 id="analysis-heading">Analysis</h3><dl class="fields"><dt>Status</dt>
                    <dd><span class="result">Not analyzed</span> <span class="secondary">This build has not been analyzed.</span></dd></dl><p><a href="/analysis/dnceng/public/101?from=%2Fbuilds%2Fdnceng%2Fpublic%2F101%3Ffrom%3D%252Fbuilds%253Ffilter%253Drepo%25253Aroslyn">Open full analysis</a></p><div class="analysis-actions"><p class="secondary">The analysis service is not running, so analysis cannot be queued.</p></div></section></section></main>
            """), actual);
    }

    [Fact]
    public async Task Detail_PendingBuild_DoesNotReportMissingDetailsAsNoFailures()
    {
        await using var app = await StartAsync();
        Seed(app);

        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/builds/dnceng/public/102?from=%2Fbuilds%3Ffilter%3Drepo%253Aroslyn");

        Assert.Equal(Expected("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/builds?filter=repo%3Aroslyn">Builds</a></li><li aria-current="page">#102</li></ol></nav>
                    <h1>Build #102</h1>
                    <nav class="list-nav build-nav" aria-label="Build list navigation"><a class="build-nav-button" href="/builds/dnceng/public/101?from=%2Fbuilds%3Ffilter%3Drepo%253Aroslyn" rel="prev" aria-label="Previous build" title="Previous build"><span class="build-nav-chevron previous" aria-hidden="true"></span></a><span class="build-nav-position">2 of 3</span><a class="build-nav-button" href="/builds/dnceng/public/105?from=%2Fbuilds%3Ffilter%3Drepo%253Aroslyn" rel="next" aria-label="Next build" title="Next build"><span class="build-nav-chevron" aria-hidden="true"></span></a></nav>
                    <section class="build-overview" aria-label="Build overview"><dl class="fields"><dt>Build</dt>
                    <dd><a href="https://dev.azure.com/dnceng/public/_build/results?buildId=102" rel="noopener noreferrer" target="_blank">#102</a> <span class="secondary">20260105.2</span></dd>
                    <dt>Result</dt>
                    <dd><span class="result result-succeeded">Succeeded</span></dd>
                    <dt>Ingestion</dt>
                    <dd><span class="ingestion ingestion-pending">Queued</span></dd><dt>Pipeline</dt>
                    <dd>roslyn-PR <span class="secondary">definition 11</span></dd>
                    <dt>Organization / project</dt>
                    <dd><a href="https://dev.azure.com/dnceng" rel="noopener noreferrer" target="_blank">dnceng</a> / <a href="https://dev.azure.com/dnceng/public" rel="noopener noreferrer" target="_blank">public</a></dd>
                    <dt>Repository</dt>
                    <dd>dotnet/roslyn</dd>
                    <dt>Branch</dt>
                    <dd>77/merge</dd><dt>Pull request</dt>
                        <dd><a href="https://github.com/dotnet/roslyn/pull/77" rel="noopener noreferrer" target="_blank">#77</a> <span>Fix &lt;parser&gt; crash</span><span class="secondary"> by <a class="metadata-link" href="https://github.com/dev" rel="noopener noreferrer" target="_blank">dev</a></span></dd><dt>Finished</dt>
                    <dd><time datetime="2026-01-05T09:00:00Z">2026-01-05 01:00</time></dd></dl></section>

            <section class="build-failures" aria-labelledby="failures-heading"><h2 id="failures-heading">Failure summary</h2><section class="state state-not-ready"><h2>Failure details not available</h2>
                <p>Ingestion is queued; failure details are not known yet.</p><p>Opening this build moves it forward in the ingestion queue (at most once every 5 minutes). Reload the page to check again.</p></section></section>

            <section class="build-sections" aria-labelledby="sections-heading"><h2 id="sections-heading">Diagnostics</h2>
                <p><a href="/builds/dnceng/public/102/jobs?from=%2Fbuilds%2Fdnceng%2Fpublic%2F102%3Ffrom%3D%252Fbuilds%253Ffilter%253Drepo%25253Aroslyn">Job timeline issues</a></p>
                <p>Open a Helix work item above for its diagnostics, console and cached file links.</p><section class="analysis" aria-labelledby="analysis-heading"><h3 id="analysis-heading">Analysis</h3><dl class="fields"><dt>Status</dt>
                    <dd><span class="result">Not analyzed</span> <span class="secondary">This build has not been analyzed.</span></dd></dl><p><a href="/analysis/dnceng/public/102?from=%2Fbuilds%2Fdnceng%2Fpublic%2F102%3Ffrom%3D%252Fbuilds%253Ffilter%253Drepo%25253Aroslyn">Open full analysis</a></p><div class="analysis-actions"><p class="secondary">The analysis service is not running, so analysis cannot be queued.</p></div></section></section></main>
            """), actual);
    }

    [Fact]
    public async Task Detail_LastAndOnlyBuilds_DisableUnavailableNavigation()
    {
        await using var app = await StartAsync();
        Seed(app);
        var client = WebShellTests.CreateClient(app);
        var results = new List<string>();

        foreach (var path in new[]
        {
            "/builds/dnceng/public/105?from=%2Fbuilds%3Ffilter%3Drepo%253Aroslyn",
            "/builds/dnceng/public/101?from=%2Fbuilds%3Ffilter%3Did%253A101",
            "/builds/dnceng/public/101",
        })
        {
            var actual = await GetMainAsync(client, path);
            var start = actual.IndexOf("<nav class=\"list-nav build-nav\"", StringComparison.Ordinal);
            var end = actual.IndexOf("</nav>", start, StringComparison.Ordinal);
            results.Add(actual[start..(end + "</nav>".Length)]);
        }

        Assert.Equal(Expected("""
            <nav class="list-nav build-nav" aria-label="Build list navigation"><a class="build-nav-button" href="/builds/dnceng/public/102?from=%2Fbuilds%3Ffilter%3Drepo%253Aroslyn" rel="prev" aria-label="Previous build" title="Previous build"><span class="build-nav-chevron previous" aria-hidden="true"></span></a><span class="build-nav-position">3 of 3</span><button class="build-nav-button" type="button" disabled="disabled" aria-label="Next build" title="Next build"><span class="build-nav-chevron" aria-hidden="true"></span></button></nav>
            <nav class="list-nav build-nav" aria-label="Build list navigation"><button class="build-nav-button" type="button" disabled="disabled" aria-label="Previous build" title="Previous build"><span class="build-nav-chevron previous" aria-hidden="true"></span></button><span class="build-nav-position">1 of 1</span><button class="build-nav-button" type="button" disabled="disabled" aria-label="Next build" title="Next build"><span class="build-nav-chevron" aria-hidden="true"></span></button></nav>
            <nav class="list-nav build-nav" aria-label="Build list navigation"><span class="secondary">Open a build from the Builds list to step through that list.</span></nav>
            """), string.Join("\n", results));
    }

    [Fact]
    public async Task Detail_MetadataLinks_EncodePathSegmentsAndDisplayText()
    {
        await using var app = await StartAsync();
        Seed(app);
        Execute(app, """
            UPDATE builds SET organization = 'eng & tools', project = 'Public Tools' WHERE build_id = 102;
            UPDATE pull_requests SET author = 'dev/name?tab=overview&x="';
            """);

        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/builds/eng%20%26%20tools/Public%20Tools/102");
        var start = actual.IndexOf("<section class=\"build-overview\"", StringComparison.Ordinal);
        var end = actual.IndexOf("</section>", start, StringComparison.Ordinal);

        Assert.Equal(Expected("""
            <section class="build-overview" aria-label="Build overview"><dl class="fields"><dt>Build</dt>
                    <dd><a href="https://dev.azure.com/eng%20%26%20tools/Public%20Tools/_build/results?buildId=102" rel="noopener noreferrer" target="_blank">#102</a> <span class="secondary">20260105.2</span></dd>
                    <dt>Result</dt>
                    <dd><span class="result result-succeeded">Succeeded</span></dd>
                    <dt>Ingestion</dt>
                    <dd><span class="ingestion ingestion-pending">Queued</span></dd><dt>Pipeline</dt>
                    <dd>roslyn-PR <span class="secondary">definition 11</span></dd>
                    <dt>Organization / project</dt>
                    <dd><a href="https://dev.azure.com/eng%20%26%20tools" rel="noopener noreferrer" target="_blank">eng &amp; tools</a> / <a href="https://dev.azure.com/eng%20%26%20tools/Public%20Tools" rel="noopener noreferrer" target="_blank">Public Tools</a></dd>
                    <dt>Repository</dt>
                    <dd>dotnet/roslyn</dd>
                    <dt>Branch</dt>
                    <dd>77/merge</dd><dt>Pull request</dt>
                        <dd><a href="https://github.com/dotnet/roslyn/pull/77" rel="noopener noreferrer" target="_blank">#77</a> <span>Fix &lt;parser&gt; crash</span><span class="secondary"> by <a class="metadata-link" href="https://github.com/dev%2Fname%3Ftab%3Doverview%26x%3D%22" rel="noopener noreferrer" target="_blank">dev/name?tab=overview&amp;x=&quot;</a></span></dd><dt>Finished</dt>
                    <dd><time datetime="2026-01-05T09:00:00Z">2026-01-05 01:00</time></dd></dl></section>
            """), actual[start..(end + "</section>".Length)]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Detail_MissingAuthor_DoesNotRenderProfileLink(string? author)
    {
        await using var app = await StartAsync();
        Seed(app);
        Runtime(app).Database.WithCommand(cmd =>
        {
            cmd.CommandText = "UPDATE pull_requests SET author = @author";
            cmd.Parameters.AddWithValue("@author", (object?)author ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        });

        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/builds/dnceng/public/102");
        var start = actual.IndexOf("<dt>Pull request</dt>", StringComparison.Ordinal);
        var end = actual.IndexOf("<dt>Finished</dt>", start, StringComparison.Ordinal);

        Assert.Equal(Expected("""
            <dt>Pull request</dt>
                        <dd><a href="https://github.com/dotnet/roslyn/pull/77" rel="noopener noreferrer" target="_blank">#77</a> <span>Fix &lt;parser&gt; crash</span></dd>
            """), actual[start..end]);
    }

    [Fact]
    public async Task Detail_IncompleteAndCanceledBuilds_ExplainMissingDetails()
    {
        await using var app = await StartAsync();
        Seed(app);
        var client = WebShellTests.CreateClient(app);
        var results = new List<string>();

        foreach (var id in new[] { 103, 104, 105, 106 })
        {
            var main = await GetMainAsync(client, $"/builds/dnceng/public/{id}");
            var start = main.IndexOf("<dt>Ingestion</dt>", StringComparison.Ordinal);
            var end = main.IndexOf("<dt>Pipeline</dt>", StringComparison.Ordinal);
            var notice = main.IndexOf("<section class=\"state", StringComparison.Ordinal);
            var noticeEnd = main.IndexOf("</section>", notice, StringComparison.Ordinal);
            results.Add($"{id}: {main[start..end].Trim()}\n{main[notice..(noticeEnd + "</section>".Length)]}");
        }

        Assert.Equal(Expected("""
            103: <dt>Ingestion</dt>
                    <dd><span class="ingestion ingestion-running">Ingesting</span> <span class="secondary">(1 attempt)</span></dd>
            <section class="state state-not-ready"><h2>Failure details not available</h2>
                <p>Ingestion is in progress; failure details are not known yet.</p></section>
            104: <dt>Ingestion</dt>
                    <dd><span class="ingestion ingestion-failed">Retrying</span> <span class="secondary">(2 attempts; next retry 2026-01-05 04:00)</span></dd><dt>Last ingestion error</dt>
                        <dd class="error-text">timeout talking to AzDO</dd>
            <section class="state state-not-ready"><h2>Failure details not available</h2>
                <p>Ingestion failed and will be retried; failure details are not known yet.</p><p>Opening this build moves it forward in the ingestion queue (at most once every 5 minutes). Reload the page to check again.</p></section>
            105: <dt>Ingestion</dt>
                    <dd><span class="ingestion ingestion-complete">Ingested</span></dd>
            <section class="state state-not-ready"><h2>Failure details not available</h2>
                <p>Tiger does not ingest failure details for canceled builds.</p></section>
            106: <dt>Ingestion</dt>
                    <dd><span class="ingestion ingestion-abandoned">Abandoned</span> <span class="secondary">(5 attempts)</span></dd><dt>Last ingestion error</dt>
                        <dd class="error-text">boom</dd>
            <section class="state state-not-ready"><h2>Failure details not available</h2>
                <p>Ingestion was abandoned after repeated failures; failure details are not available.</p></section>
            """), string.Join("\n", results));
    }

    [Fact]
    public async Task Detail_BuildNoLongerInOriginatingList_ExplainsMissingNextPrevious()
    {
        await using var app = await StartAsync();
        Seed(app);

        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/builds/dnceng/public/106?from=%2Fbuilds%3Ffilter%3Drepo%253Aroslyn");
        var start = actual.IndexOf("<nav class=\"list-nav build-nav\"", StringComparison.Ordinal);
        var end = actual.IndexOf("</nav>", start, StringComparison.Ordinal);

        Assert.Equal(Expected("""
            <nav class="list-nav build-nav" aria-label="Build list navigation"><span class="secondary">This build is no longer in the list it was opened from, so next and previous are not available.</span></nav>
            """), actual[start..(end + "</nav>".Length)]);
    }

    [Fact]
    public async Task Detail_ExpiredOrUnknownBuild_IsNotFound()
    {
        await using var app = await StartAsync();
        Seed(app);
        // Retention removes the build (and its dependent rows) while a tab still links to it.
        Execute(app, """
            DELETE FROM build_timeline_issues WHERE build_id = 101;
            DELETE FROM test_results WHERE run_id = 1010;
            DELETE FROM test_runs WHERE build_id = 101;
            DELETE FROM builds WHERE build_id = 101;
            """);
        var client = WebShellTests.CreateClient(app);

        var expired = await GetMainAsync(client, "/builds/dnceng/public/101?from=%2Fbuilds%3Ffilter%3Drepo%253Aroslyn");
        var wrongProject = await GetMainAsync(client, "/builds/dnceng/internal/102");

        Assert.Equal(Expected("""
            404
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/builds?filter=repo%3Aroslyn">Builds</a></li><li aria-current="page">#101</li></ol></nav>
                    <h1>Build #101</h1>
                    <section class="state state-not-found"><h2>Build not found</h2>
                <p>Build <code>101</code> in <code>dnceng/public</code> is not in Tiger&#x27;s cache. It may have been removed by retention, or it was never ingested.</p></section></main>
            """), expired);
        Assert.Equal(Expected("""
            404
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/builds">Builds</a></li><li aria-current="page">#102</li></ol></nav>
                    <h1>Build #102</h1>
                    <section class="state state-not-found"><h2>Build not found</h2>
                <p>Build <code>102</code> in <code>dnceng/internal</code> is not in Tiger&#x27;s cache. It may have been removed by retention, or it was never ingested.</p></section></main>
            """), wrongProject);
    }

    [Fact]
    public async Task UnknownBuildsPath_IsNotFound()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var results = new List<string>();

        foreach (var path in new[] { "/builds/dnceng/public/abc", "/builds/dnceng", "/builds/dnceng/public/1/extra" })
        {
            var response = await client.GetAsync(path);
            results.Add($"{path} {(int)response.StatusCode}");
        }

        Assert.Equal(Expected("""
            /builds/dnceng/public/abc 404
            /builds/dnceng 404
            /builds/dnceng/public/1/extra 404
            """), string.Join("\n", results));
    }

    [Fact]
    public async Task Prioritization_EnqueuesIncompleteBuildsOncePerCooldown()
    {
        await using var app = await StartAsync();
        Seed(app);
        var client = WebShellTests.CreateClient(app);
        var ingestion = Runtime(app).Ingestion;
        var counts = new List<string>();

        async Task Get(string path)
        {
            var response = await client.GetAsync(path);
            counts.Add($"{path} {(int)response.StatusCode} queued={ingestion.PriorityQueueLength}");
        }

        // Only pending (102) and failed (104) builds can be claimed; running, complete and
        // abandoned builds are not enqueued.
        await Get("/builds");
        await Get("/builds");
        await Get("/builds/dnceng/public/102");
        await Get("/builds/dnceng/public/101");
        _time.Advance(BuildPrioritizer.Cooldown - TimeSpan.FromSeconds(1));
        await Get("/builds");
        _time.Advance(TimeSpan.FromSeconds(1));
        await Get("/builds/dnceng/public/104");
        await Get("/builds");

        Assert.Equal(Expected("""
            /builds 200 queued=2
            /builds 200 queued=2
            /builds/dnceng/public/102 200 queued=2
            /builds/dnceng/public/101 200 queued=2
            /builds 200 queued=2
            /builds/dnceng/public/104 200 queued=3
            /builds 200 queued=4
            """), string.Join("\n", counts));
    }

    [Fact]
    public async Task RuntimeNotCreatedYet_PagesAreExplicitlyNotReady()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var app = ServeHost.Build(
            ServeHost.DefaultPort,
            _ =>
            {
                entered.Set();
                release.Wait();
                return CreateRuntime();
            },
            web => web.UseTestServer());
        var start = Task.Run(() => app.StartAsync());
        try
        {
            entered.Wait();
            var client = WebShellTests.CreateClient(app);
            Assert.Equal(Expected("""
                503
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Builds</li></ol></nav>
                        <h1>Builds</h1>
                        <section class="state state-not-ready"><h2>Builds not available yet</h2>
                    <p>Tiger is still starting its background services. Reload this page in a moment.</p></section></main>
                503
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/builds">Builds</a></li><li aria-current="page">#101</li></ol></nav>
                        <h1>Build #101</h1>
                        <section class="state state-not-ready"><h2>Builds not available yet</h2>
                    <p>Tiger is still starting its background services. Reload this page in a moment.</p></section></main>
                """), await GetMainAsync(client, "/builds") + "\n" + await GetMainAsync(client, "/builds/dnceng/public/101"));
        }
        finally
        {
            release.Set();
            await start;
            await app.DisposeAsync();
        }
    }
}
