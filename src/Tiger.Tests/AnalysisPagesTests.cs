using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tiger.Dashboard.Web;
using Xunit;

namespace Tiger.Tests;

/// <summary>
/// The Analysis area (BLD-7, ANL-1..4): the list, the shared detail reached from Builds and
/// Analysis, the transcript viewer and the confirmed queue actions (RUN-6).
/// </summary>
public partial class AnalysisPagesTests : IDisposable
{
    private const string Origin = "http://127.0.0.1:5199";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"tiger-analysis-{Guid.NewGuid()}");
    private readonly TigerContext _context;

    public AnalysisPagesTests()
    {
        Directory.CreateDirectory(_directory);
        _context = new TigerContext(_directory, TigerEnvironment.CreateCredential(), null, new TigerConfig { Sources = [] });
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    private string LogDirectory => Path.Combine(_context.ConfigDirectory, TigerUtils.AnalysisLogsDirectoryName);

    /// <summary>
    /// Starts the serve pipeline. Only the analysis worker can start (when
    /// <paramref name="startAnalysis"/> is set); its analyzer is replaced by <paramref name="analyzer"/>.
    /// </summary>
    private async Task<WebApplication> StartAsync(
        bool seed = true, bool startAnalysis = false, Func<string, int, string, bool, CancellationToken, Task>? analyzer = null)
    {
        var app = ServeHost.Build(ServeHost.DefaultPort,
            _ =>
            {
                var runtime = new TigerRuntime(_context,
                    lifecycle => startAnalysis && lifecycle.Name == "Analysis" ? lifecycle : lifecycle with { Start = () => { } },
                    serviceLog: new ServiceLog(new UtcTimeProvider(), "analysis"));
                runtime.Analysis.AnalyzerOverride = analyzer;
                return runtime;
            },
            web => web.UseTestServer());
        await app.StartAsync();
        if (seed)
        {
            Seed(Database(app));
        }
        return app;
    }

    private static TigerDatabase Database(WebApplication app) =>
        app.Services.GetRequiredService<TigerRuntimeHostedService>().Runtime!.Database;

    private sealed class UtcTimeProvider : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private const string Diagnosis = """
        The **compiler** crashed. See [issue](https://github.com/dotnet/roslyn/issues/1) and [bad](javascript:alert(1)).
        Also <https://example.org/a>, <mailto:dev@example.org>, [local](/builds) and ![shot](https://example.org/x.png).

        <script>alert(1)</script>

        | Step | Result |
        |---|---|
        | build | failed |
        """;

    private static string LegacyFullDiagnosis => "Legacy " + new string('x', 600) + " end.";

    private void Seed(TigerDatabase database)
    {
        Directory.CreateDirectory(LogDirectory);
        var smallLog = Path.Combine(LogDirectory, "1.md");
        File.WriteAllText(smallLog, "# Analysis of build 1\n\nShort *transcript*.\n");
        var legacyLog = Path.Combine(LogDirectory, "3.md");
        File.WriteAllText(legacyLog, $"# Prompt\n\n## Diagnosis\nprompt text\n\n## Transcript\n## Category\ninfrastructure\n\n## Diagnosis\n{LegacyFullDiagnosis}\n\n## Confidence\nhigh\n");
        var largeLog = Path.Combine(LogDirectory, "7.md");
        File.WriteAllText(largeLog, new string('a', AnalysisQueries.LogDisplayLimit) + "TAIL");
        var outsideLog = Path.Combine(_directory, "outside.md");
        File.WriteAllText(outsideLog, "outside");
        var missingLog = Path.Combine(LogDirectory, "missing.md");
        var legacySummary = LegacyFullDiagnosis[..500] + "...";

        database.WithCommand(cmd =>
        {
            cmd.CommandText = """
                INSERT INTO builds (organization, project, build_id, build_number, definition_name, definition_id,
                    status, result, source_branch, repository_name, pr_number, finish_time, ingestion_status)
                VALUES
                    ('dnceng', 'public', 1, '20261201.1', 'roslyn-CI', 1, 'completed', 'failed', 'refs/heads/main', 'dotnet/roslyn', NULL, '2026-12-01T10:00:00Z', 'complete'),
                    ('dnceng', 'public', 2, '20261201.2', 'roslyn-CI', 1, 'completed', 'failed', 'refs/heads/main', 'dotnet/roslyn', NULL, '2026-12-01T10:00:00Z', 'complete'),
                    ('dnceng', 'public', 3, '20261201.3', 'roslyn-CI', 1, 'completed', 'failed', 'refs/heads/main', 'dotnet/roslyn', NULL, '2026-12-01T10:00:00Z', 'complete'),
                    ('dnceng', 'public', 4, '20261201.4', 'roslyn-CI', 1, 'completed', 'failed', 'refs/heads/main', 'dotnet/roslyn', NULL, '2026-12-01T10:00:00Z', 'complete'),
                    ('dnceng', 'public', 5, '20261201.5', 'roslyn-CI', 1, 'completed', 'failed', 'refs/heads/main', 'dotnet/roslyn', NULL, '2026-12-01T10:00:00Z', 'complete'),
                    ('dnceng', 'public', 6, '20261201.6', 'roslyn-CI', 1, 'completed', 'failed', 'refs/heads/main', 'dotnet/roslyn', NULL, '2026-12-01T10:00:00Z', 'complete'),
                    ('dnceng', 'public', 7, '20261201.7', 'roslyn-CI', 1, 'completed', 'failed', 'refs/heads/main', 'dotnet/roslyn', NULL, '2026-12-01T10:00:00Z', 'complete'),
                    ('dnceng', 'public', 8, '20261201.8', 'roslyn-CI', 1, 'completed', 'failed', 'refs/heads/main', 'dotnet/roslyn', NULL, '2026-12-01T10:00:00Z', 'complete'),
                    ('dnceng', 'public', 9, '20261201.9', 'roslyn-CI', 1, 'completed', 'failed', 'refs/heads/main', 'dotnet/roslyn', NULL, '2026-12-01T10:00:00Z', 'complete');
                INSERT INTO known_issues (repository, issue_number, title) VALUES ('dotnet/runtime', 77, 'Old format');
                INSERT INTO build_analyses (organization, build_id, status, category, confidence, diagnosis_summary, log_path, created_at, completed_at)
                VALUES
                    ('dnceng', 1, 'complete', 'test-failure', 'high', @diagnosis, @smallLog, '2026-12-01 11:00:00', '2026-12-01 11:05:00'),
                    ('dnceng', 2, 'skipped', 'known-issue', NULL, @knownIssues, NULL, '2026-12-01 10:50:00', '2026-12-01 10:51:00'),
                    ('dnceng', 3, 'complete', 'infrastructure', 'high', @legacy, @legacyLog, '2026-12-01 10:40:00', '2026-12-01 10:45:00'),
                    ('dnceng', 4, 'failed', NULL, NULL, 'Copilot <failed> to start', NULL, '2026-12-01 10:30:00', '2026-12-01 10:31:00'),
                    ('dnceng', 5, 'running', NULL, NULL, NULL, NULL, '2026-12-01 10:20:00', NULL),
                    ('dnceng', 7, 'complete', 'build-break', 'low', 'Large', @largeLog, '2026-12-01 10:10:00', '2026-12-01 10:11:00'),
                    ('dnceng', 8, 'complete', 'build-break', 'low', 'Outside', @outsideLog, '2026-12-01 10:09:00', '2026-12-01 10:10:00'),
                    ('dnceng', 9, 'complete', 'build-break', 'low', 'Missing', @missingLog, '2026-12-01 10:08:00', '2026-12-01 10:09:00');
                """;
            cmd.Parameters.AddWithValue("@diagnosis", Diagnosis.ReplaceLineEndings("\n"));
            cmd.Parameters.AddWithValue("@knownIssues",
                "Matches known issue(s): [dotnet/roslyn#12](https://github.com/dotnet/roslyn/issues/12): [Known Build Error] New format\n#77: Old format\nPlain line");
            cmd.Parameters.AddWithValue("@legacy", legacySummary);
            cmd.Parameters.AddWithValue("@smallLog", smallLog);
            cmd.Parameters.AddWithValue("@legacyLog", legacyLog);
            cmd.Parameters.AddWithValue("@largeLog", largeLog);
            cmd.Parameters.AddWithValue("@outsideLog", outsideLog);
            cmd.Parameters.AddWithValue("@missingLog", missingLog);
            cmd.ExecuteNonQuery();
        });
    }

    private static async Task<string> GetMainAsync(HttpClient client, string path, HttpMethod? method = null)
    {
        var response = await client.SendAsync(new HttpRequestMessage(method ?? HttpMethod.Get, path));
        return await MainAsync(response);
    }

    private static async Task<string> MainAsync(HttpResponseMessage response)
    {
        var body = (await response.Content.ReadAsStringAsync()).ReplaceLineEndings("\n");
        var start = body.IndexOf("<main>", StringComparison.Ordinal);
        var end = body.IndexOf("</main>", StringComparison.Ordinal);
        var main = start < 0 || end < 0 ? body : body[start..(end + "</main>".Length)];
        return $"{(int)response.StatusCode}\n{main}";
    }

    private static string Expected(string value) => WebShellTests.Expected(value);


    [Fact]
    public async Task List_NoAnalyses_ShowsEmptyState()
    {
        await using var app = await StartAsync(seed: false);
        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/analysis");
        Assert.Equal(Expected("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Analysis</li></ol></nav>
                    <h1>Analysis</h1>
                    <section class="state state-empty"><h2>No analyses yet</h2>
                <p>Failed builds will be analyzed automatically. To analyze a specific build, open it from <a href="/builds">Builds</a>. Reload this page to check again.</p></section></main>
            """), actual);
    }

    [Fact]
    public async Task List_ShowsRecentAnalysesLinkedToSharedDetail()
    {
        await using var app = await StartAsync();
        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/analysis");
        Assert.Equal(Expected("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Analysis</li></ol></nav>
                    <h1>Analysis</h1>
                    <p class="list-summary">Showing all 8 analyses. Reload the page to see progress and new analyses.</p>
                    <table class="data-table analyses"><thead><tr><th scope="col">Build</th>
                                <th scope="col">Pipeline</th>
                                <th scope="col">Organization / project</th>
                                <th scope="col">Status</th>
                                <th scope="col">Category</th>
                                <th scope="col">Started</th>
                                <th scope="col">Diagnosis</th></tr></thead>
                        <tbody><tr><td><a href="/analysis/dnceng/public/1?from=%2Fanalysis">#1</a> <span class="secondary">20261201.1</span></td>
                                    <td>roslyn-CI</td>
                                    <td>dnceng / public</td>
                                    <td><span class="result result-succeeded">Complete</span></td>
                                    <td>test-failure</td>
                                    <td><time datetime="2026-12-01T11:00:00Z">2026-12-01 11:00</time></td>
                                    <td class="wrap">The **compiler** crashed. See [issue](https://github.com/dotnet/roslyn/issues...</td></tr><tr><td><a href="/analysis/dnceng/public/2?from=%2Fanalysis">#2</a> <span class="secondary">20261201.2</span></td>
                                    <td>roslyn-CI</td>
                                    <td>dnceng / public</td>
                                    <td><span class="result result-succeeded">Known issue</span></td>
                                    <td>known-issue</td>
                                    <td><time datetime="2026-12-01T10:50:00Z">2026-12-01 10:50</time></td>
                                    <td class="wrap">Matches known issue(s): [dotnet/roslyn#12](https://github.com/dotnet/roslyn/i...</td></tr><tr><td><a href="/analysis/dnceng/public/3?from=%2Fanalysis">#3</a> <span class="secondary">20261201.3</span></td>
                                    <td>roslyn-CI</td>
                                    <td>dnceng / public</td>
                                    <td><span class="result result-succeeded">Complete</span></td>
                                    <td>infrastructure</td>
                                    <td><time datetime="2026-12-01T10:40:00Z">2026-12-01 10:40</time></td>
                                    <td class="wrap">Legacy xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx...</td></tr><tr><td><a href="/analysis/dnceng/public/4?from=%2Fanalysis">#4</a> <span class="secondary">20261201.4</span></td>
                                    <td>roslyn-CI</td>
                                    <td>dnceng / public</td>
                                    <td><span class="result result-failed">Failed</span></td>
                                    <td>-</td>
                                    <td><time datetime="2026-12-01T10:30:00Z">2026-12-01 10:30</time></td>
                                    <td class="wrap">Copilot &lt;failed&gt; to start</td></tr><tr><td><a href="/analysis/dnceng/public/5?from=%2Fanalysis">#5</a> <span class="secondary">20261201.5</span></td>
                                    <td>roslyn-CI</td>
                                    <td>dnceng / public</td>
                                    <td><span class="result result-failed">Interrupted</span></td>
                                    <td>-</td>
                                    <td><time datetime="2026-12-01T10:20:00Z">2026-12-01 10:20</time></td>
                                    <td class="wrap">-</td></tr><tr><td><a href="/analysis/dnceng/public/7?from=%2Fanalysis">#7</a> <span class="secondary">20261201.7</span></td>
                                    <td>roslyn-CI</td>
                                    <td>dnceng / public</td>
                                    <td><span class="result result-succeeded">Complete</span></td>
                                    <td>build-break</td>
                                    <td><time datetime="2026-12-01T10:10:00Z">2026-12-01 10:10</time></td>
                                    <td class="wrap">Large</td></tr><tr><td><a href="/analysis/dnceng/public/8?from=%2Fanalysis">#8</a> <span class="secondary">20261201.8</span></td>
                                    <td>roslyn-CI</td>
                                    <td>dnceng / public</td>
                                    <td><span class="result result-succeeded">Complete</span></td>
                                    <td>build-break</td>
                                    <td><time datetime="2026-12-01T10:09:00Z">2026-12-01 10:09</time></td>
                                    <td class="wrap">Outside</td></tr><tr><td><a href="/analysis/dnceng/public/9?from=%2Fanalysis">#9</a> <span class="secondary">20261201.9</span></td>
                                    <td>roslyn-CI</td>
                                    <td>dnceng / public</td>
                                    <td><span class="result result-succeeded">Complete</span></td>
                                    <td>build-break</td>
                                    <td><time datetime="2026-12-01T10:08:00Z">2026-12-01 10:08</time></td>
                                    <td class="wrap">Missing</td></tr></tbody></table></main>
            """), actual);
    }

    [Fact]
    public async Task Detail_FromAnalysisList_ShowsSanitizedFullDiagnosisAndTranscriptLink()
    {
        await using var app = await StartAsync();
        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/analysis/dnceng/public/1?from=%2Fanalysis");
        Assert.Equal(Expected("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li aria-current="page">#1</li></ol></nav>
                    <h1>Analysis #1</h1>
                    <section class="analysis" aria-labelledby="analysis-summary-heading"><h2 id="analysis-summary-heading" class="visually-hidden">Analysis summary</h2><dl class="fields"><dt>Status</dt>
                    <dd><span class="result result-succeeded">Complete</span> <span class="secondary">Analysis completed.</span></dd><dt>Organization / project</dt>
                        <dd>dnceng / public</dd>
                        <dt>Build</dt>
                        <dd><a href="/builds/dnceng/public/1?from=%2Fanalysis%2Fdnceng%2Fpublic%2F1%3Ffrom%3D%252Fanalysis">#1</a> <span class="secondary">20261201.1</span></dd>
                        <dt>Pipeline</dt>
                        <dd>roslyn-CI</dd>
                        <dt>Branch</dt>
                        <dd>main</dd><dt>Category</dt>
                        <dd>test-failure</dd><dt>Confidence</dt>
                            <dd>high</dd><dt>Started</dt>
                        <dd><time datetime="2026-12-01T11:00:00Z">2026-12-01 11:00</time></dd>
                        <dt>Completed</dt>
                        <dd><time datetime="2026-12-01T11:05:00Z">2026-12-01 11:05</time></dd></dl><h2>Diagnosis</h2><div class="markdown"><p>The <strong>compiler</strong> crashed. See <a href="https://github.com/dotnet/roslyn/issues/1" rel="noopener noreferrer" target="_blank">issue</a> and bad.
            Also <a href="https://example.org/a" rel="noopener noreferrer" target="_blank">https://example.org/a</a>, mailto:dev@example.org, <a href="/builds">local</a> and shot.</p>
            <p>&lt;script&gt;alert(1)&lt;/script&gt;</p>
            <table>
            <thead>
            <tr>
            <th>Step</th>
            <th>Result</th>
            </tr>
            </thead>
            <tbody>
            <tr>
            <td>build</td>
            <td>failed</td>
            </tr>
            </tbody>
            </table>
            </div><h2>Transcript</h2><p><a href="/analysis/dnceng/public/1/log?from=%2Fanalysis%2Fdnceng%2Fpublic%2F1%3Ffrom%3D%252Fanalysis">View transcript</a></p><div class="analysis-actions"><p class="secondary">The analysis service is not running, so analysis cannot be queued.</p></div><p><a href="/agents/compose/analysis/dnceng/public/1?from=%2Fanalysis%2Fdnceng%2Fpublic%2F1%3Ffrom%3D%252Fanalysis">Create agent task</a></p></section></main>
            """), actual);
    }

    [Fact]
    public async Task Detail_FromBuild_LinksBackToBuild()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var build = await GetMainAsync(client, "/builds/dnceng/public/1");
        var link = OpenFullAnalysisRegex().Match(build).Groups["href"].Value.Replace("&amp;", "&");
        var actual = $"{link}\n{await GetMainAsync(client, link)}";
        Assert.Equal(Expected("""
            /analysis/dnceng/public/1?from=%2Fbuilds%2Fdnceng%2Fpublic%2F1
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/builds/dnceng/public/1">Builds</a></li><li><a href="/analysis">Analysis</a></li><li aria-current="page">#1</li></ol></nav>
                    <h1>Analysis #1</h1>
                    <section class="analysis" aria-labelledby="analysis-summary-heading"><h2 id="analysis-summary-heading" class="visually-hidden">Analysis summary</h2><dl class="fields"><dt>Status</dt>
                    <dd><span class="result result-succeeded">Complete</span> <span class="secondary">Analysis completed.</span></dd><dt>Organization / project</dt>
                        <dd>dnceng / public</dd>
                        <dt>Build</dt>
                        <dd><a href="/builds/dnceng/public/1?from=%2Fanalysis%2Fdnceng%2Fpublic%2F1%3Ffrom%3D%252Fbuilds%252Fdnceng%252Fpublic%252F1">#1</a> <span class="secondary">20261201.1</span></dd>
                        <dt>Pipeline</dt>
                        <dd>roslyn-CI</dd>
                        <dt>Branch</dt>
                        <dd>main</dd><dt>Category</dt>
                        <dd>test-failure</dd><dt>Confidence</dt>
                            <dd>high</dd><dt>Started</dt>
                        <dd><time datetime="2026-12-01T11:00:00Z">2026-12-01 11:00</time></dd>
                        <dt>Completed</dt>
                        <dd><time datetime="2026-12-01T11:05:00Z">2026-12-01 11:05</time></dd></dl><h2>Diagnosis</h2><div class="markdown"><p>The <strong>compiler</strong> crashed. See <a href="https://github.com/dotnet/roslyn/issues/1" rel="noopener noreferrer" target="_blank">issue</a> and bad.
            Also <a href="https://example.org/a" rel="noopener noreferrer" target="_blank">https://example.org/a</a>, mailto:dev@example.org, <a href="/builds">local</a> and shot.</p>
            <p>&lt;script&gt;alert(1)&lt;/script&gt;</p>
            <table>
            <thead>
            <tr>
            <th>Step</th>
            <th>Result</th>
            </tr>
            </thead>
            <tbody>
            <tr>
            <td>build</td>
            <td>failed</td>
            </tr>
            </tbody>
            </table>
            </div><h2>Transcript</h2><p><a href="/analysis/dnceng/public/1/log?from=%2Fanalysis%2Fdnceng%2Fpublic%2F1%3Ffrom%3D%252Fbuilds%252Fdnceng%252Fpublic%252F1">View transcript</a></p><div class="analysis-actions"><p class="secondary">The analysis service is not running, so analysis cannot be queued.</p></div><p><a href="/agents/compose/analysis/dnceng/public/1?from=%2Fanalysis%2Fdnceng%2Fpublic%2F1%3Ffrom%3D%252Fbuilds%252Fdnceng%252Fpublic%252F1">Create agent task</a></p></section></main>
            """), actual);
    }

    [Theory]
    [InlineData(1, "embed-complete")]
    [InlineData(4, "embed-failed")]
    public async Task BuildDetail_EmbedsFullAnalysis(int buildId, string name)
    {
        await using var app = await StartAsync(startAnalysis: true);
        var build = await GetMainAsync(WebShellTests.CreateClient(app), $"/builds/dnceng/public/{buildId}");
        var actual = AnalysisSectionRegex().Match(build).Value;
        var expected = name switch
        {
            "embed-complete" => """
                <section class="analysis" aria-labelledby="analysis-heading"><h3 id="analysis-heading">Analysis</h3><dl class="fields"><dt>Status</dt>
                        <dd><span class="result result-succeeded">Complete</span> <span class="secondary">Analysis completed.</span></dd><dt>Category</dt>
                            <dd>test-failure</dd><dt>Started</dt>
                            <dd><time datetime="2026-12-01T11:00:00Z">2026-12-01 11:00</time></dd>
                            <dt>Completed</dt>
                            <dd><time datetime="2026-12-01T11:05:00Z">2026-12-01 11:05</time></dd></dl><div class="markdown"><p>The <strong>compiler</strong> crashed. See <a href="https://github.com/dotnet/roslyn/issues/1" rel="noopener noreferrer" target="_blank">issue</a> and bad.
                Also <a href="https://example.org/a" rel="noopener noreferrer" target="_blank">https://example.org/a</a>, mailto:dev@example.org, <a href="/builds">local</a> and shot.</p>
                <p>&lt;script&gt;alert(1)&lt;/script&gt;</p>
                <table>
                <thead>
                <tr>
                <th>Step</th>
                <th>Result</th>
                </tr>
                </thead>
                <tbody>
                <tr>
                <td>build</td>
                <td>failed</td>
                </tr>
                </tbody>
                </table>
                </div><p><a href="/analysis/dnceng/public/1?from=%2Fbuilds%2Fdnceng%2Fpublic%2F1">Open full analysis</a></p><div class="analysis-actions"><p><a class="button" href="/analysis/dnceng/public/1/queue?mode=normal&amp;from=%2Fbuilds%2Fdnceng%2Fpublic%2F1">Re-run analysis</a>
                                <a class="button" href="/analysis/dnceng/public/1/queue?mode=full&amp;from=%2Fbuilds%2Fdnceng%2Fpublic%2F1">Force full analysis</a></p>
                            <p class="secondary">Force full analysis skips the known-issue check and always runs the AI diagnosis. Both ask for confirmation first.</p></div></section>
                """,
            "embed-failed" => """
                <section class="analysis" aria-labelledby="analysis-heading"><h3 id="analysis-heading">Analysis</h3><dl class="fields"><dt>Status</dt>
                        <dd><span class="result result-failed">Failed</span> <span class="secondary">Analysis failed. The error is shown below.</span></dd><dt>Category</dt>
                            <dd>-</dd><dt>Started</dt>
                            <dd><time datetime="2026-12-01T10:30:00Z">2026-12-01 10:30</time></dd>
                            <dt>Completed</dt>
                            <dd><time datetime="2026-12-01T10:31:00Z">2026-12-01 10:31</time></dd></dl><p class="error-text wrap">Copilot &lt;failed&gt; to start</p><p><a href="/analysis/dnceng/public/4?from=%2Fbuilds%2Fdnceng%2Fpublic%2F4">Open full analysis</a></p><div class="analysis-actions"><p><a class="button" href="/analysis/dnceng/public/4/queue?mode=normal&amp;from=%2Fbuilds%2Fdnceng%2Fpublic%2F4">Re-run analysis</a>
                                <a class="button" href="/analysis/dnceng/public/4/queue?mode=full&amp;from=%2Fbuilds%2Fdnceng%2Fpublic%2F4">Force full analysis</a></p>
                            <p class="secondary">Force full analysis skips the known-issue check and always runs the AI diagnosis. Both ask for confirmation first.</p></div></section>
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        Assert.Equal(Expected(expected), actual);
    }

    [Fact]
    public async Task BuildDetail_LongDiagnosis_RendersCompleteMarkdown()
    {
        await using var app = await StartAsync();
        var paragraph = new string('x', AnalysisQueries.LogDisplayLimit + 1);
        Database(app).WithCommand(cmd =>
        {
            cmd.CommandText = "UPDATE build_analyses SET diagnosis_summary = @diagnosis WHERE organization = 'dnceng' AND build_id = 1";
            cmd.Parameters.AddWithValue("@diagnosis", $$"""
                [Build #1](https://dev.azure.com/dnceng/public/_build/results?buildId=1)

                {{paragraph}}

                ## Evidence

                - First **failure**
                - Final item

                ```text
                complete log tail
                ```

                Final diagnosis.
                """);
            cmd.ExecuteNonQuery();
        });

        var build = await GetMainAsync(WebShellTests.CreateClient(app), "/builds/dnceng/public/1");
        var actual = MarkdownRegex().Match(build).Value;
        Assert.Equal(Expected($$"""
            <div class="markdown"><p><a href="https://dev.azure.com/dnceng/public/_build/results?buildId=1" rel="noopener noreferrer" target="_blank">Build #1</a></p>
            <p>{{paragraph}}</p>
            <h2>Evidence</h2>
            <ul>
            <li>First <strong>failure</strong></li>
            <li>Final item</li>
            </ul>
            <pre><code class="language-text">complete log tail
            </code></pre>
            <p>Final diagnosis.</p>
            </div>
            """), actual);
    }

    [Fact]
    public async Task BuildDetail_LegacyTruncatedDiagnosis_IsRecoveredFromTranscript()
    {
        await using var app = await StartAsync();
        var build = await GetMainAsync(WebShellTests.CreateClient(app), "/builds/dnceng/public/3");
        Assert.Equal(Expected($$"""
            <div class="markdown"><p>{{LegacyFullDiagnosis}}</p>
            </div>
            """), MarkdownRegex().Match(build).Value);
    }

    [Fact]
    public async Task BuildDetail_KnownIssues_RendersAllLinkedAndPlainEntries()
    {
        await using var app = await StartAsync();
        var build = await GetMainAsync(WebShellTests.CreateClient(app), "/builds/dnceng/public/2");
        Assert.Equal("""
            <ul class="known-issues"><li><a href="https://github.com/dotnet/roslyn/issues/12" rel="noopener noreferrer" target="_blank">dotnet/roslyn#12</a> New format</li><li><a href="https://github.com/dotnet/runtime/issues/77" rel="noopener noreferrer" target="_blank">dotnet/runtime#77</a> Old format</li><li>Plain line</li></ul>
            """, KnownIssuesRegex().Match(build).Value);
    }

    [Fact]
    public async Task BuildDetail_LongError_IsCompleteEncodedPlainText()
    {
        await using var app = await StartAsync();
        var error = "[not a link](https://example.org) <failed> " + new string('x', 600) + " final error.";
        Database(app).WithCommand(cmd =>
        {
            cmd.CommandText = "UPDATE build_analyses SET diagnosis_summary = @error WHERE organization = 'dnceng' AND build_id = 4";
            cmd.Parameters.AddWithValue("@error", error);
            cmd.ExecuteNonQuery();
        });

        var build = await GetMainAsync(WebShellTests.CreateClient(app), "/builds/dnceng/public/4");
        Assert.Equal($"""
            <p class="error-text wrap">{WebUtility.HtmlEncode(error)}</p>
            """, ErrorRegex().Match(build).Value);
    }

    [Fact]
    public async Task Detail_KnownIssue_LinksNewAndOldFormatsAndKeepsPlainLines()
    {
        await using var app = await StartAsync();
        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/analysis/dnceng/public/2");
        Assert.Equal(Expected("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li aria-current="page">#2</li></ol></nav>
                    <h1>Analysis #2</h1>
                    <section class="analysis" aria-labelledby="analysis-summary-heading"><h2 id="analysis-summary-heading" class="visually-hidden">Analysis summary</h2><dl class="fields"><dt>Status</dt>
                    <dd><span class="result result-succeeded">Known issue</span> <span class="secondary">Analysis completed: the failure matches known issues, so no AI diagnosis was run.</span></dd><dt>Organization / project</dt>
                        <dd>dnceng / public</dd>
                        <dt>Build</dt>
                        <dd><a href="/builds/dnceng/public/2?from=%2Fanalysis%2Fdnceng%2Fpublic%2F2">#2</a> <span class="secondary">20261201.2</span></dd>
                        <dt>Pipeline</dt>
                        <dd>roslyn-CI</dd>
                        <dt>Branch</dt>
                        <dd>main</dd><dt>Category</dt>
                        <dd>known-issue</dd><dt>Confidence</dt>
                            <dd>-</dd><dt>Started</dt>
                        <dd><time datetime="2026-12-01T10:50:00Z">2026-12-01 10:50</time></dd>
                        <dt>Completed</dt>
                        <dd><time datetime="2026-12-01T10:51:00Z">2026-12-01 10:51</time></dd></dl><h2>Known issues</h2><ul class="known-issues"><li><a href="https://github.com/dotnet/roslyn/issues/12" rel="noopener noreferrer" target="_blank">dotnet/roslyn#12</a> New format</li><li><a href="https://github.com/dotnet/runtime/issues/77" rel="noopener noreferrer" target="_blank">dotnet/runtime#77</a> Old format</li><li>Plain line</li></ul><h2>Transcript</h2><p class="secondary">No transcript was saved for this analysis.</p><div class="analysis-actions"><p class="secondary">The analysis service is not running, so analysis cannot be queued.</p></div><p><a href="/agents/compose/analysis/dnceng/public/2?from=%2Fanalysis%2Fdnceng%2Fpublic%2F2">Create agent task</a></p></section></main>
            """), actual);
    }

    [Fact]
    public async Task Detail_LegacyTruncatedDiagnosis_IsRecoveredFromTranscript()
    {
        await using var app = await StartAsync();
        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/analysis/dnceng/public/3");
        Assert.Equal(Expected("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li aria-current="page">#3</li></ol></nav>
                    <h1>Analysis #3</h1>
                    <section class="analysis" aria-labelledby="analysis-summary-heading"><h2 id="analysis-summary-heading" class="visually-hidden">Analysis summary</h2><dl class="fields"><dt>Status</dt>
                    <dd><span class="result result-succeeded">Complete</span> <span class="secondary">Analysis completed.</span></dd><dt>Organization / project</dt>
                        <dd>dnceng / public</dd>
                        <dt>Build</dt>
                        <dd><a href="/builds/dnceng/public/3?from=%2Fanalysis%2Fdnceng%2Fpublic%2F3">#3</a> <span class="secondary">20261201.3</span></dd>
                        <dt>Pipeline</dt>
                        <dd>roslyn-CI</dd>
                        <dt>Branch</dt>
                        <dd>main</dd><dt>Category</dt>
                        <dd>infrastructure</dd><dt>Confidence</dt>
                            <dd>high</dd><dt>Started</dt>
                        <dd><time datetime="2026-12-01T10:40:00Z">2026-12-01 10:40</time></dd>
                        <dt>Completed</dt>
                        <dd><time datetime="2026-12-01T10:45:00Z">2026-12-01 10:45</time></dd></dl><h2>Diagnosis</h2><div class="markdown"><p>Legacy xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx end.</p>
            </div><h2>Transcript</h2><p><a href="/analysis/dnceng/public/3/log?from=%2Fanalysis%2Fdnceng%2Fpublic%2F3">View transcript</a></p><div class="analysis-actions"><p class="secondary">The analysis service is not running, so analysis cannot be queued.</p></div><p><a href="/agents/compose/analysis/dnceng/public/3?from=%2Fanalysis%2Fdnceng%2Fpublic%2F3">Create agent task</a></p></section></main>
            """), actual);
    }

    [Theory]
    [InlineData(4, "failed")]
    [InlineData(5, "interrupted")]
    [InlineData(6, "not-analyzed")]
    public async Task Detail_OtherStates_AreExplicit(int buildId, string name)
    {
        await using var app = await StartAsync();
        var actual = await GetMainAsync(WebShellTests.CreateClient(app), $"/analysis/dnceng/public/{buildId}");
        var expected = name switch
        {
            "failed" => """
                200
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li aria-current="page">#4</li></ol></nav>
                        <h1>Analysis #4</h1>
                        <section class="analysis" aria-labelledby="analysis-summary-heading"><h2 id="analysis-summary-heading" class="visually-hidden">Analysis summary</h2><dl class="fields"><dt>Status</dt>
                        <dd><span class="result result-failed">Failed</span> <span class="secondary">Analysis failed. The error is shown below.</span></dd><dt>Organization / project</dt>
                            <dd>dnceng / public</dd>
                            <dt>Build</dt>
                            <dd><a href="/builds/dnceng/public/4?from=%2Fanalysis%2Fdnceng%2Fpublic%2F4">#4</a> <span class="secondary">20261201.4</span></dd>
                            <dt>Pipeline</dt>
                            <dd>roslyn-CI</dd>
                            <dt>Branch</dt>
                            <dd>main</dd><dt>Category</dt>
                            <dd>-</dd><dt>Confidence</dt>
                                <dd>-</dd><dt>Started</dt>
                            <dd><time datetime="2026-12-01T10:30:00Z">2026-12-01 10:30</time></dd>
                            <dt>Completed</dt>
                            <dd><time datetime="2026-12-01T10:31:00Z">2026-12-01 10:31</time></dd></dl><h2>Error</h2><p class="error-text wrap">Copilot &lt;failed&gt; to start</p><h2>Transcript</h2><p class="secondary">No transcript was saved for this analysis.</p><div class="analysis-actions"><p class="secondary">The analysis service is not running, so analysis cannot be queued.</p></div><p><a href="/agents/compose/analysis/dnceng/public/4?from=%2Fanalysis%2Fdnceng%2Fpublic%2F4">Create agent task</a></p></section></main>
                """,
            "interrupted" => """
                200
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li aria-current="page">#5</li></ol></nav>
                        <h1>Analysis #5</h1>
                        <section class="analysis" aria-labelledby="analysis-summary-heading"><h2 id="analysis-summary-heading" class="visually-hidden">Analysis summary</h2><dl class="fields"><dt>Status</dt>
                        <dd><span class="result result-failed">Interrupted</span> <span class="secondary">Analysis did not finish: it was running when Tiger stopped. Re-run it to try again.</span></dd><dt>Organization / project</dt>
                            <dd>dnceng / public</dd>
                            <dt>Build</dt>
                            <dd><a href="/builds/dnceng/public/5?from=%2Fanalysis%2Fdnceng%2Fpublic%2F5">#5</a> <span class="secondary">20261201.5</span></dd>
                            <dt>Pipeline</dt>
                            <dd>roslyn-CI</dd>
                            <dt>Branch</dt>
                            <dd>main</dd><dt>Category</dt>
                            <dd>-</dd><dt>Confidence</dt>
                                <dd>-</dd><dt>Started</dt>
                            <dd><time datetime="2026-12-01T10:20:00Z">2026-12-01 10:20</time></dd>
                            <dt>Completed</dt>
                            <dd>-</dd></dl><div class="analysis-actions"><p class="secondary">The analysis service is not running, so analysis cannot be queued.</p></div></section></main>
                """,
            "not-analyzed" => """
                200
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li aria-current="page">#6</li></ol></nav>
                        <h1>Analysis #6</h1>
                        <section class="analysis" aria-labelledby="analysis-summary-heading"><h2 id="analysis-summary-heading" class="visually-hidden">Analysis summary</h2><dl class="fields"><dt>Status</dt>
                        <dd><span class="result">Not analyzed</span> <span class="secondary">This build has not been analyzed.</span></dd><dt>Organization / project</dt>
                            <dd>dnceng / public</dd>
                            <dt>Build</dt>
                            <dd><a href="/builds/dnceng/public/6?from=%2Fanalysis%2Fdnceng%2Fpublic%2F6">#6</a> <span class="secondary">20261201.6</span></dd>
                            <dt>Pipeline</dt>
                            <dd>roslyn-CI</dd>
                            <dt>Branch</dt>
                            <dd>main</dd></dl><div class="analysis-actions"><p class="secondary">The analysis service is not running, so analysis cannot be queued.</p></div></section></main>
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        Assert.Equal(Expected(expected), actual);
    }

    [Fact]
    public async Task Detail_UnknownBuild_IsNotFound()
    {
        await using var app = await StartAsync();
        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/analysis/dnceng/public/404");
        Assert.Equal(Expected("""
            404
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li aria-current="page">#404</li></ol></nav>
                    <h1>Analysis #404</h1>
                    <section class="state state-not-found"><h2>Build not found</h2>
                <p>Build <code>404</code> in <code>dnceng/public</code> is not in Tiger&#x27;s cache, so its analysis cannot be shown. It may have been removed by retention, or it was never ingested.</p></section></main>
            """), actual);
    }

    [Fact]
    public async Task Log_Small_RendersTranscriptWithDownload()
    {
        await using var app = await StartAsync();
        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/analysis/dnceng/public/1/log?from=%2Fanalysis%2Fdnceng%2Fpublic%2F1");
        Assert.Equal(Expected("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/analysis/dnceng/public/1">#1</a></li><li aria-current="page">Transcript</li></ol></nav>
                    <h1>Transcript #1</h1>
                    <nav class="list-nav" aria-label="Transcript navigation"><a href="/analysis/dnceng/public/1/log?download=1" download>Download full transcript</a></nav><div class="markdown"><h1>Analysis of build 1</h1>
            <p>Short <em>transcript</em>.</p>
            </div></main>
            """), actual);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?all=0")]
    [InlineData("?all=true")]
    public async Task Log_Large_IsCappedWithNotice(string query)
    {
        await using var app = await StartAsync();
        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/analysis/dnceng/public/7/log" + query);
        Assert.Equal(Expected("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/analysis/dnceng/public/7">#7</a></li><li aria-current="page">Transcript</li></ol></nav>
                    <h1>Transcript #7</h1>
                    <nav class="list-nav" aria-label="Transcript navigation"><a href="/analysis/dnceng/public/7/log?download=1" download>Download full transcript</a><a href="/analysis/dnceng/public/7/log?all=1">Show all</a></nav><p class="notice" role="status">This transcript is 9.8 KB; only the first 10,000 characters are shown. Select Show all to read the entire transcript inline, or download it.</p><div class="markdown"><p>{a x 10000}</p>
            </div></main>
            """),
            actual.Replace(new string('a', AnalysisQueries.LogDisplayLimit), "{a x 10000}"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Log_Large_PreservesContextWhenShowingAll(bool showAll)
    {
        await using var app = await StartAsync();
        var actual = await GetMainAsync(WebShellTests.CreateClient(app),
            "/analysis/dnceng/public/7/log?from=%2Fanalysis%3Ffilter%3Dfailed" + (showAll ? "&all=1" : ""));
        var content = new string('a', AnalysisQueries.LogDisplayLimit) + (showAll ? "TAIL" : "");
        var showAllLink = showAll ? "" : """<a href="/analysis/dnceng/public/7/log?all=1&amp;from=%2Fanalysis%3Ffilter%3Dfailed">Show all</a>""";
        var notice = showAll ? "" : """<p class="notice" role="status">This transcript is 9.8 KB; only the first 10,000 characters are shown. Select Show all to read the entire transcript inline, or download it.</p>""";
        Assert.Equal(Expected($"""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/analysis?filter=failed">#7</a></li><li aria-current="page">Transcript</li></ol></nav>
                    <h1>Transcript #7</h1>
                    <nav class="list-nav" aria-label="Transcript navigation"><a href="/analysis/dnceng/public/7/log?download=1" download>Download full transcript</a>{showAllLink}</nav>{notice}<div class="markdown"><p>{content}</p>
            </div></main>
            """), actual);
    }

    [Theory]
    [InlineData(10_000)]
    [InlineData(1_000_000)]
    public async Task Log_ShowAll_RendersCompleteMarkdown(int prefixLength)
    {
        await using var app = await StartAsync();
        var prefix = new string('a', prefixLength);
        File.WriteAllText(Path.Combine(LogDirectory, "7.md"), prefix + "\n\n**TAIL**\n\n<script>alert(1)</script>");
        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/analysis/dnceng/public/7/log?all=1");
        Assert.Equal(Expected($"""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/analysis/dnceng/public/7">#7</a></li><li aria-current="page">Transcript</li></ol></nav>
                    <h1>Transcript #7</h1>
                    <nav class="list-nav" aria-label="Transcript navigation"><a href="/analysis/dnceng/public/7/log?download=1" download>Download full transcript</a></nav><div class="markdown"><p>{prefix}</p>
            <p><strong>TAIL</strong></p>
            <p>&lt;script&gt;alert(1)&lt;/script&gt;</p>
            </div></main>
            """), actual);
    }

    [Theory]
    [InlineData(4, "none", "")]
    [InlineData(8, "outside", "")]
    [InlineData(9, "missing", "")]
    [InlineData(6, "no-analysis", "")]
    [InlineData(4, "none", "?all=1")]
    [InlineData(8, "outside", "?all=1")]
    [InlineData(9, "missing", "?all=1")]
    [InlineData(6, "no-analysis", "?all=1")]
    public async Task Log_Unavailable_IsExplicitNotFound(int buildId, string name, string query)
    {
        await using var app = await StartAsync();
        var actual = await GetMainAsync(WebShellTests.CreateClient(app), $"/analysis/dnceng/public/{buildId}/log" + query);
        var expected = name switch
        {
            "none" => """
                404
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/analysis/dnceng/public/4">#4</a></li><li aria-current="page">Transcript</li></ol></nav>
                        <h1>Transcript #4</h1>
                        <section class="state state-not-found"><h2>Transcript not available</h2>
                    <p>No transcript was saved for this analysis.</p></section></main>
                """,
            "outside" => """
                404
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/analysis/dnceng/public/8">#8</a></li><li aria-current="page">Transcript</li></ol></nav>
                        <h1>Transcript #8</h1>
                        <section class="state state-not-found"><h2>Transcript not available</h2>
                    <p>The transcript is not in Tiger&#x27;s analysis log directory, so it is not served.</p></section></main>
                """,
            "missing" => """
                404
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/analysis/dnceng/public/9">#9</a></li><li aria-current="page">Transcript</li></ol></nav>
                        <h1>Transcript #9</h1>
                        <section class="state state-not-found"><h2>Transcript not available</h2>
                    <p>The transcript file no longer exists. It may have been deleted.</p></section></main>
                """,
            "no-analysis" => """
                404
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/analysis/dnceng/public/6">#6</a></li><li aria-current="page">Transcript</li></ol></nav>
                        <h1>Transcript #6</h1>
                        <section class="state state-not-found"><h2>No analysis</h2>
                    <p>Build #6 has not been analyzed, so there is no transcript.</p></section></main>
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        Assert.Equal(Expected(expected), actual);
    }

    [Theory]
    [InlineData("")]
    [InlineData("&all=1")]
    public async Task Log_Download_ReturnsWholeFileAsAttachment(string query)
    {
        await using var app = await StartAsync();
        var response = await WebShellTests.CreateClient(app).GetAsync("/analysis/dnceng/public/7/log?download=1" + query);
        var body = await response.Content.ReadAsStringAsync();
        var actual = string.Join("\n",
            $"{(int)response.StatusCode} {response.Content.Headers.ContentType}",
            response.Content.Headers.ContentDisposition?.ToString(),
            body.Length,
            body[^4..]);
        Assert.Equal(Expected("""
            200 text/markdown; charset=utf-8
            attachment; filename=tiger-analysis-dnceng-public-7.md; filename*=UTF-8''tiger-analysis-dnceng-public-7.md
            10004
            TAIL
            """), actual);
    }

    [Fact]
    public async Task Log_DownloadOutsideLogDirectory_IsNotServed()
    {
        await using var app = await StartAsync();
        var response = await WebShellTests.CreateClient(app).GetAsync("/analysis/dnceng/public/8/log?download=1");
        Assert.Equal("404 text/html; charset=utf-8", $"{(int)response.StatusCode} {response.Content.Headers.ContentType}");
    }

    [Theory]
    [InlineData("normal")]
    [InlineData("full")]
    public async Task Queue_Confirm_ExplainsModeBeforeQueueing(string mode)
    {
        await using var app = await StartAsync(startAnalysis: true);
        var actual = TokenRegex().Replace(
            await GetMainAsync(WebShellTests.CreateClient(app), $"/analysis/dnceng/public/1/queue?mode={mode}&from=%2Fanalysis"),
            "value=\"{token}\"");
        var expected = mode switch
        {
            "normal" => """
                200
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/analysis/dnceng/public/1?from=%2Fanalysis">#1</a></li><li aria-current="page">Queue</li></ol></nav>
                        <h1>Re-run analysis #1</h1>
                        <section class="confirm" aria-labelledby="confirm-heading"><h2 id="confirm-heading">Re-run analysis for build #1?</h2>
                            <p>roslyn-CI <span class="secondary">20261201.1, main</span></p><p>Analysis first checks the failure against known issues and runs the AI diagnosis only when none match.</p><p>The current analysis result is replaced when the new analysis is queued.</p><p class="secondary">The analysis runs in the background and continues if you leave the page.</p>
                            <form method="post" action="/analysis/dnceng/public/1/queue"><input type="hidden" name="__RequestVerificationToken" value="{token}" />
                                <input type="hidden" name="mode" value="normal" /><input type="hidden" name="from" value="/analysis" /><button type="submit">Re-run analysis</button>
                                <a href="/analysis/dnceng/public/1?from=%2Fanalysis">Cancel</a></form></section></main>
                """,
            "full" => """
                200
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/analysis/dnceng/public/1?from=%2Fanalysis">#1</a></li><li aria-current="page">Queue</li></ol></nav>
                        <h1>Force full analysis #1</h1>
                        <section class="confirm" aria-labelledby="confirm-heading"><h2 id="confirm-heading">Force full analysis for build #1?</h2>
                            <p>roslyn-CI <span class="secondary">20261201.1, main</span></p><p>Force full analysis skips the known-issue check and always runs the AI diagnosis, even when the failure matches a known issue.</p><p>The current analysis result is replaced when the new analysis is queued.</p><p class="secondary">The analysis runs in the background and continues if you leave the page.</p>
                            <form method="post" action="/analysis/dnceng/public/1/queue"><input type="hidden" name="__RequestVerificationToken" value="{token}" />
                                <input type="hidden" name="mode" value="full" /><input type="hidden" name="from" value="/analysis" /><button type="submit">Force full analysis</button>
                                <a href="/analysis/dnceng/public/1?from=%2Fanalysis">Cancel</a></form></section></main>
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
        Assert.Equal(Expected(expected), actual);
    }

    [Fact]
    public async Task Queue_InvalidMode_IsBadRequest()
    {
        await using var app = await StartAsync(startAnalysis: true);
        var actual = await GetMainAsync(WebShellTests.CreateClient(app), "/analysis/dnceng/public/1/queue?mode=bogus");
        Assert.Equal(Expected("""
            400
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/analysis/dnceng/public/1">#1</a></li><li aria-current="page">Queue</li></ol></nav>
                    <h1>Re-run analysis #1</h1>
                    <section class="state state-error"><h2>Unknown analysis mode</h2>
                <p>Choose <a href="/analysis/dnceng/public/1/queue?mode=normal">Analysis</a> or <a href="/analysis/dnceng/public/1/queue?mode=full">Force full analysis</a>.</p></section></main>
            """), actual);
    }

    [Fact]
    public async Task Queue_ServiceStoppedAfterConfirm_PostRerendersUnavailableWithoutQueueing()
    {
        await using var app = await StartAsync(startAnalysis: true);
        var client = WebShellTests.CreateClient(app);
        var request = await PostAsync(client, "/analysis/dnceng/public/6/queue", "normal", "");
        var runtime = app.Services.GetRequiredService<TigerRuntimeHostedService>().Runtime!;
        await runtime.Analysis.StopAsync();
        var actual = await MainAsync(await client.SendAsync(request));
        Assert.Equal(Expected("""
            503
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/analysis/dnceng/public/6">#6</a></li><li aria-current="page">Queue</li></ol></nav>
                    <h1>Queue analysis #6</h1>
                    <section class="state state-unavailable"><h2>Analysis cannot be queued</h2>
                <p>The analysis service is not running, so analysis cannot be queued.</p></section></main>
            """), actual);
        Assert.Equal(AnalysisWorkState.None, runtime.Analysis.GetWorkState("dnceng", 6));
        Assert.Null(runtime.Database.GetBuildAnalysis("dnceng", 6));
    }

    [Fact]
    public async Task Queue_PostThenDuplicateWhileRunning_ReusesExistingWork()
    {
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var calls = new List<string>();
        TigerDatabase? database = null;
        await using var app = await StartAsync(startAnalysis: true, analyzer: async (org, id, project, full, ct) =>
        {
            lock (calls)
            {
                calls.Add($"{org}/{project}/{id} full={full}");
            }
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            database!.UpdateBuildAnalysis(org, id, "complete", category: "test-failure", confidence: "high", diagnosisSummary: "Fake diagnosis");
        });
        var runtime = app.Services.GetRequiredService<TigerRuntimeHostedService>().Runtime!;
        database = runtime.Database;
        var client = WebShellTests.CreateClient(app);

        var first = await client.SendAsync(await PostAsync(client, "/analysis/dnceng/public/6/queue", "full", "/builds/dnceng/public/6"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = await client.SendAsync(await PostAsync(client, "/analysis/dnceng/public/6/queue", "normal", "/builds/dnceng/public/6"));
        var running = await GetMainAsync(client, second.Headers.Location!.ToString());

        release.SetResult();
        for (var i = 0; i < 200 && runtime.Analysis.GetWorkState("dnceng", 6) != AnalysisWorkState.None; i++)
        {
            await Task.Delay(50);
        }
        var completed = await GetMainAsync(client, "/analysis/dnceng/public/6");

        var actual = string.Join("\n",
            $"{(int)first.StatusCode} {first.Headers.Location}",
            $"{(int)second.StatusCode} {second.Headers.Location}",
            Notice(running),
            Status(running),
            Status(completed),
            string.Join(", ", calls));
        Assert.Equal(Expected("""
            302 /analysis/dnceng/public/6?from=%2Fbuilds%2Fdnceng%2Fpublic%2F6&result=queued
            302 /analysis/dnceng/public/6?from=%2Fbuilds%2Fdnceng%2Fpublic%2F6&result=in-progress
            <p class="notice" role="status">An analysis was already queued or running for this build, so nothing new was queued. Its status is shown below.</p>
            <dt>Status</dt>
                    <dd><span class="result result-partial">Running</span> <span class="secondary">Force full analysis is running. Reload this page to check progress.</span></dd>
            <dt>Status</dt>
                    <dd><span class="result result-succeeded">Complete</span> <span class="secondary">Force full analysis completed.</span></dd>
            dnceng/public/6 full=True
            """), actual);
    }

    [Fact]
    public async Task HeadAndUnknownSubpaths()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var actual = string.Join("\n", await Task.WhenAll(
            Status(client, HttpMethod.Head, "/analysis"),
            Status(client, HttpMethod.Head, "/analysis/dnceng/public/1"),
            Status(client, HttpMethod.Head, "/analysis/dnceng/public/1/log"),
            Status(client, HttpMethod.Get, "/analysis/dnceng/public/1/other"),
            Status(client, HttpMethod.Get, "/analysis/dnceng")));
        Assert.Equal(Expected("""
            HEAD /analysis 200
            HEAD /analysis/dnceng/public/1 200
            HEAD /analysis/dnceng/public/1/log 200
            GET /analysis/dnceng/public/1/other 404
            GET /analysis/dnceng 404
            """), actual);
    }

    private static async Task<string> Status(HttpClient client, HttpMethod method, string path)
    {
        var response = await client.SendAsync(new HttpRequestMessage(method, path));
        return $"{method} {path} {(int)response.StatusCode}";
    }

    private static string Notice(string main) => NoticeRegex().Match(main).Value;

    private static string Status(string main) => StatusRegex().Match(main).Value;

    /// <summary>
    /// Builds a same-origin form POST using the token and cookie issued by the confirm page.
    /// </summary>
    private static async Task<HttpRequestMessage> PostAsync(HttpClient client, string path, string mode, string from)
    {
        var confirm = await client.GetAsync($"{path}?mode={mode}");
        var body = await confirm.Content.ReadAsStringAsync();
        var token = HiddenTokenRegex().Match(body);
        var cookie = confirm.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(
            [
                new(token.Groups["name"].Value, token.Groups["value"].Value),
                new("mode", mode),
                new("from", from),
            ]),
        };
        request.Headers.Add("Cookie", cookie);
        request.Headers.Add("Origin", Origin);
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        return request;
    }

    [GeneratedRegex("<a href=\"(?<href>/analysis/[^\"]+)\">Open full analysis</a>")]
    private static partial Regex OpenFullAnalysisRegex();

    [GeneratedRegex("value=\"[^\"]{40,}\"")]
    private static partial Regex TokenRegex();

    [GeneratedRegex("<input type=\"hidden\" name=\"(?<name>__RequestVerificationToken[^\"]*)\" value=\"(?<value>[^\"]+)\"")]
    private static partial Regex HiddenTokenRegex();

    [GeneratedRegex("<section class=\"analysis\".*?</section>", RegexOptions.Singleline)]
    private static partial Regex AnalysisSectionRegex();

    [GeneratedRegex("<div class=\"markdown\">.*?</div>", RegexOptions.Singleline)]
    private static partial Regex MarkdownRegex();

    [GeneratedRegex("<ul class=\"known-issues\">.*?</ul>", RegexOptions.Singleline)]
    private static partial Regex KnownIssuesRegex();

    [GeneratedRegex("<p class=\"error-text wrap\">.*?</p>", RegexOptions.Singleline)]
    private static partial Regex ErrorRegex();

    [GeneratedRegex("<p class=\"notice\"[^>]*>.*?</p>", RegexOptions.Singleline)]
    private static partial Regex NoticeRegex();

    [GeneratedRegex("<dt>Status</dt>.*?</dd>", RegexOptions.Singleline)]
    private static partial Regex StatusRegex();
}
