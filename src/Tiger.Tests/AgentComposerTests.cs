using System.Net;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tiger.Dashboard.Web;
using Xunit;

namespace Tiger.Tests;

public partial class AgentComposerTests : IDisposable
{
    private const string TestPath = "/agents/compose/test/alpha/public/100/1?name=Foo%2F%3CT%3E%20%26%20test";
    private const string AnalysisPath = "/agents/compose/analysis/alpha/public/10";
    private const string Session = "12345678-1234-1234-1234-123456789abc";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"tiger-compose-{Guid.NewGuid():N}");
    private readonly List<string> _calls = [];

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    private async Task<WebApplication> StartAsync()
    {
        Directory.CreateDirectory(_directory);
        var context = new TigerContext(_directory, TigerEnvironment.CreateCredential(), null, new TigerConfig { Sources = [] });
        var app = ServeHost.Build(ServeHost.DefaultPort,
            _ => new TigerRuntime(context, lifecycle => lifecycle with { Start = () => { } }),
            web => web.UseTestServer());
        app.Services.GetRequiredService<AgentTasks>().Run = (args, _) =>
        {
            _calls.Add(string.Join("\n", args.Select((arg, index) => index == 3 ? "PROMPT_FILE" : arg)));
            return Task.FromResult(new AgentCommandResult(0, $"Created session https://github.com/copilot/tasks/{Session}", ""));
        };
        await app.StartAsync();
        Runtime(app).Database.WithCommand(command =>
        {
            command.CommandText = TestFailurePagesTests.SeedSql + """

                INSERT INTO build_analyses (organization, build_id, status, category, diagnosis_summary)
                VALUES ('alpha', 10, 'complete', 'test-failure', 'The **compiler** crashed.
                Preserve the last diagnosis line.');
                """;
            command.ExecuteNonQuery();
        });
        return app;
    }

    private static TigerRuntime Runtime(WebApplication app) => app.Services.GetRequiredService<TigerRuntimeHostedService>().Runtime!;
    private static AgentSubmissions Submissions(WebApplication app) => app.Services.GetRequiredService<AgentSubmissions>();

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string tokenPage,
        params KeyValuePair<string, string>[] values)
    {
        var page = await client.GetAsync(tokenPage);
        var token = TokenRegex().Match(await page.Content.ReadAsStringAsync());
        if (!token.Success)
        {
            page = await client.GetAsync(AnalysisPath);
            token = TokenRegex().Match(await page.Content.ReadAsStringAsync());
        }
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent([new("__RequestVerificationToken", token.Groups[1].Value), .. values]),
        };
        request.Headers.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
        request.Headers.Add("Origin", ServeHost.GetUrl(ServeHost.DefaultPort));
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        return await client.SendAsync(request);
    }

    private static async Task<string> ReviewAsync(HttpClient client, string path, string instructions = "")
    {
        var response = await PostAsync(client, path, path, new("name", "Foo/<T> & test"), new("instructions", instructions));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }

    private static string Id(string path) => path.Split('/')[^1];

    private static string Normalize(string html) => BetweenTagsRegex().Replace(html.Replace("&#xD;", "").ReplaceLineEndings("\n").Trim(), "><");

    private static async Task<string> MainAsync(HttpResponseMessage response)
    {
        var html = await response.Content.ReadAsStringAsync();
        html = html[html.IndexOf("<main>", StringComparison.Ordinal)..(html.IndexOf("</main>", StringComparison.Ordinal) + 7)];
        html = TokenRegex().Replace(html, "name=\"__RequestVerificationToken\" value=\"TOKEN\"");
        html = SubmissionRegex().Replace(html, "/agents/submissions/REVIEW");
        return $"{(int)response.StatusCode}\n{Normalize(html)}";
    }

    private static string Page(string body) => Normalize($"""
        <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
            <li><a href="/">Tiger</a></li><li><a href="/agents">Agents</a></li><li aria-current="page">Create agent task</li>
        </ol></nav><h1>Create agent task</h1>{body}</main>
        """);

    [Fact]
    public async Task AnalysisComposer_OptionalInstructions_FullRenderedForm()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        Assert.Equal("200\n" + Page("""
            <section class="agent-composer" aria-label="Agent task composer"><dl class="fields">
                <dt>Repository</dt><dd>dotnet/parser</dd><dt>Title</dt><dd>Build Analysis: parser-CI #10</dd>
            </dl><h2>Context</h2><pre class="source">## Diagnosis&#xA;&#xA;The **compiler** crashed.&#xA;Preserve the last diagnosis line.&#xA;</pre>
            <form method="post" action="/agents/compose/analysis/alpha/public/10">
                <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
                <input type="hidden" name="from" value="/analysis/alpha/public/10" />
                <input type="hidden" name="name" value="" />
                <label for="instructions">Additional instructions (optional)</label>
                <textarea id="instructions" name="instructions" rows="8"></textarea>
                <button type="submit">Review exact final prompt</button><a href="/analysis/alpha/public/10">Cancel</a>
            </form></section>
            """), await MainAsync(await client.GetAsync(AnalysisPath)));
        Assert.Equal("", string.Join("\n", _calls));
    }

    [Fact]
    public async Task Review_ShowsExactCompletePrompt_AndRequiredInstructionsAreServerValidated()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var invalid = await PostAsync(client, TestPath, TestPath, new("name", "Foo/<T> & test"), new("instructions", " \t"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var invalidHtml = await invalid.Content.ReadAsStringAsync();
        Assert.Equal("Instructions are required for test-failure tasks.",
            WebUtility.HtmlDecode(NoticeRegex().Match(invalidHtml).Groups[1].Value));
        Assert.False(Directory.Exists(Path.Combine(_directory, "agent-tasks")));
        var path = await ReviewAsync(client, TestPath, "  Fix this.\nKeep <evidence>.  ");
        var entry = Submissions(app).Find(Id(path))!;
        var expected = """
            # Test Failure: Foo/<T> & test

            ## Failure Details

            - **Test:** `Foo/<T> & test`
            - **Repository:** dotnet/parser
            - **Build:** [#10](https://dev.azure.com/alpha/public/_build/results?buildId=10)
            - **Run:** Windows
            - **Failed in:** 3 build(s)

            ## Error Message

            ```
            old <error>
            full second line
            ```

            ## Stack Trace

            ```
            old stack
            ```

            ## Instructions

            Fix this.
            Keep <evidence>.

            """;
        Assert.Equal(expected, entry.Prompt, ignoreLineEndingDifferences: true);
        Assert.Equal(entry.Prompt, await File.ReadAllTextAsync(entry.FilePath));
        var html = await client.GetStringAsync(path);
        Assert.Equal(expected, WebUtility.HtmlDecode(SourceRegex().Match(html).Groups[1].Value), ignoreLineEndingDifferences: true);
        Assert.Equal("", string.Join("\n", _calls));
        Assert.Equal("Review", Submissions(app).Find(Id(path))!.State);
    }

    [Fact]
    public async Task Review_FromTestOverview_IncludesFailingBuilds()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var response = await PostAsync(client, TestPath, TestPath, new("name", "Foo/<T> & test"),
            new("builds", "all"), new("instructions", "Fix this."));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var entry = Submissions(app).Find(Id(response.Headers.Location!.OriginalString))!;
        Assert.Equal("""
            # Test Failure: Foo/<T> & test

            ## Failure Details

            - **Test:** `Foo/<T> & test`
            - **Repository:** dotnet/parser
            - **Build:** [#10](https://dev.azure.com/alpha/public/_build/results?buildId=10)
            - **Run:** Windows
            - **Failed in:** 3 build(s)

            ## Error Message

            ```
            old <error>
            full second line
            ```

            ## Stack Trace

            ```
            old stack
            ```

            ## Builds With This Failure

            Latest 3 of 3 failing build(s) across all sources:

            - [beta/private #10](https://dev.azure.com/beta/private/_build/results?buildId=10) — runtime-PR — PR #42 — finished 2026-12-01T10:00:00Z
            - [alpha/other #11](https://dev.azure.com/alpha/other/_build/results?buildId=11) — parser-CI — release — finished 2026-11-30T11:00:00Z
            - [alpha/public #10](https://dev.azure.com/alpha/public/_build/results?buildId=10) — parser-CI — main — finished 2026-11-30T10:00:00Z

            ## Instructions

            Fix this.

            """, entry.Prompt, ignoreLineEndingDifferences: true);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  Investigate.\n\nPreserve evidence.  ")]
    public async Task AnalysisReview_UsesCompleteDiagnosisAndOptionalInstructions(string instructions)
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var path = await ReviewAsync(client, AnalysisPath, instructions);
        var expected = instructions.Length == 0 ? """
            # Build Analysis: parser-CI #10

            ## Diagnosis

            The **compiler** crashed.
            Preserve the last diagnosis line.

            """ : """
            # Build Analysis: parser-CI #10

            ## Diagnosis

            The **compiler** crashed.
            Preserve the last diagnosis line.

            ## Instructions

            Investigate.

            Preserve evidence.

            """;
        Assert.Equal(expected, Submissions(app).Find(Id(path))!.Prompt, ignoreLineEndingDifferences: true);
        Assert.Equal("", string.Join("\n", _calls));
    }

    private static string SubmissionPage(AgentSubmission entry, bool review)
    {
        var prompt = HtmlEncoder.Default.Encode(entry.Prompt);
        var controls = review ? """
            <p>Review the complete prompt above. Confirming sends this saved snapshot to GitHub using the server's gh account, even if the source changes. Submission continues if you navigate away or disconnect.</p>
            <form method="post" action="/agents/submissions/REVIEW/submit">
                <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
                <button type="submit">Confirm and submit task</button></form>
            <form method="post" action="/agents/submissions/REVIEW/cancel">
                <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
                <button type="submit">Cancel review</button></form>
            """ : "";
        var session = review ? "" : $"""
            <p>Session: <a href="/agents/{Session}">{Session}</a></p>
            """;
        return "200\n" + Page($"""
            <section class="agent-composer" aria-label="Agent task composer"><dl class="fields">
                <dt>Repository</dt><dd>dotnet/parser</dd><dt>Title</dt><dd>Build Analysis: parser-CI #10</dd>
            </dl><section class="notice" role="status"><h2>Task submission: {(review ? "Review" : "Succeeded")}</h2>
                <p>{(review ? "Nothing has been submitted." : "Agent task created and tracked by Tiger.")}</p>{session}
            </section><h2>Exact final prompt</h2><pre class="source">{prompt}</pre>{controls}
            <p class="secondary">Reviews and submission results are kept in this server process only. Refresh never submits or retries a task. After a failure or restart, check GitHub before making a new review.</p>
            <p><a href="/agents/submissions/REVIEW">Refresh submission</a></p></section>
            """);
    }

    [Fact]
    public async Task ReviewAndSuccessfulResult_HaveCompleteViews()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var path = await ReviewAsync(client, AnalysisPath);
        var entry = Submissions(app).Find(Id(path))!;
        Assert.Equal(SubmissionPage(entry, review: true), await MainAsync(await client.GetAsync(path)));
        await PostAsync(client, path + "/submit", path);
        await Submissions(app).WaitAsync(Id(path));
        Assert.Equal(SubmissionPage(entry, review: false), await MainAsync(await client.GetAsync(path)));
    }

    [Fact]
    public async Task Confirm_IsSingleUse_TracksReturnedSession_AndSurvivesNavigationAndDisconnect()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var complete = new TaskCompletionSource<AgentCommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken submissionToken = default;
        string? submittedPrompt = null;
        app.Services.GetRequiredService<AgentTasks>().Run = async (args, ct) =>
        {
            _calls.Add(string.Join("\n", args.Select((arg, index) => index == 3 ? "PROMPT_FILE" : arg)));
            submittedPrompt = await File.ReadAllTextAsync(args[3], ct);
            submissionToken = ct;
            started.SetResult();
            return await complete.Task.WaitAsync(ct);
        };
        var path = await ReviewAsync(client, AnalysisPath);
        var other = await ReviewAsync(client, AnalysisPath, "Different reviewed prompt.");
        var reviewed = Submissions(app).Find(Id(path))!;
        Runtime(app).Database.WithCommand(command =>
        {
            command.CommandText = "UPDATE build_analyses SET diagnosis_summary = 'changed after review'";
            command.ExecuteNonQuery();
        });
        var first = await PostAsync(client, path + "/submit", path);
        Assert.Equal(path, first.Headers.Location!.OriginalString);
        await started.Task;
        Assert.Equal("Running", Submissions(app).Find(Id(path))!.State);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(client, path + "/submit", path)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(client, other + "/submit", other)).StatusCode);
        Assert.Equal(("Reused", Id(path)), (Submissions(app).Find(Id(other))!.State, Submissions(app).Find(Id(other))!.ReusedId));
        client.Dispose();
        Assert.False(submissionToken.IsCancellationRequested);
        complete.SetResult(new(0, $"Session: {Session}", ""));
        await Submissions(app).WaitAsync(Id(path));
        var entry = Submissions(app).Find(Id(path))!;
        Assert.Equal(("Succeeded", Session), (entry.State, entry.SessionId));
        Assert.Equal(reviewed.Prompt, submittedPrompt);
        Assert.Equal("""
            agent-task
            create
            -F
            PROMPT_FILE
            -R
            dotnet/parser
            """, string.Join("\n", _calls), ignoreLineEndingDifferences: true);
        var tracking = Runtime(app).Database.WithCommand(command =>
        {
            command.CommandText = "SELECT session_id || char(10) || repository || char(10) || test_name || char(10) || file_path FROM agent_tasks";
            return (string)command.ExecuteScalar()!;
        });
        Assert.Equal($"{Session}\ndotnet/parser\nparser-CI #10\n{entry.FilePath}", tracking);
        var refresh = WebShellTests.CreateClient(app);
        await refresh.GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(refresh, path + "/submit", path)).StatusCode);
        Assert.Equal("""
            agent-task
            create
            -F
            PROMPT_FILE
            -R
            dotnet/parser
            """, string.Join("\n", _calls), ignoreLineEndingDifferences: true);
    }

    [Fact]
    public async Task Cancel_InvalidatesReview_AndSubmitReplayDoesNothing()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var path = await ReviewAsync(client, AnalysisPath);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(client, path + "/cancel", path)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(client, path + "/submit", path)).StatusCode);
        Assert.Equal(("Canceled", "Review canceled. Nothing was submitted."),
            (Submissions(app).Find(Id(path))!.State, Submissions(app).Find(Id(path))!.Message));
        Assert.Equal("", string.Join("\n", _calls));
        Assert.Equal("", string.Join("\n", Runtime(app).Database.GetAgentTaskSessionIds()));
    }

    [Theory]
    [InlineData(1, "", "authentication <denied>", "gh agent-task failed (exit 1). authentication <denied>")]
    [InlineData(0, "Created, but no session returned", "", "GitHub did not return a session ID. Submission may have succeeded.")]
    public async Task Failures_AreExplicit_AndCannotReplay(int exit, string output, string error, string expected)
    {
        await using var app = await StartAsync();
        app.Services.GetRequiredService<AgentTasks>().Run = (_, _) =>
        {
            _calls.Add("create");
            return Task.FromResult(new AgentCommandResult(exit, output, error));
        };
        var client = WebShellTests.CreateClient(app);
        var path = await ReviewAsync(client, AnalysisPath);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(client, path + "/submit", path)).StatusCode);
        await Submissions(app).WaitAsync(Id(path));
        var entry = Submissions(app).Find(Id(path))!;
        var message = expected + " Check GitHub before starting a new review; the external task may have been created. This confirmation will not retry.";
        Assert.Equal(("Failed", message, (string?)null), (entry.State, entry.Message, entry.SessionId));
        var page = await client.GetStringAsync(path);
        Assert.Equal(message, WebUtility.HtmlDecode(StatusMessageRegex().Match(page).Groups[1].Value));
        await PostAsync(client, path + "/submit", path);
        Assert.Equal("create", string.Join("\n", _calls));
        Assert.Equal("", string.Join("\n", Runtime(app).Database.GetAgentTaskSessionIds()));
    }

    [Fact]
    public async Task SavedPromptTampering_IsNotSubmitted_AndShutdownAwaitsWork()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var path = await ReviewAsync(client, AnalysisPath);
        await File.WriteAllTextAsync(Submissions(app).Find(Id(path))!.FilePath, "unreviewed");
        await PostAsync(client, path + "/submit", path);
        await Submissions(app).WaitAsync(Id(path));
        Assert.Equal("Failed", Submissions(app).Find(Id(path))!.State);
        Assert.Equal("", string.Join("\n", _calls));
        app.Services.GetRequiredService<AgentTasks>().Run = async (_, ct) =>
        {
            _calls.Add("create");
            await Task.Delay(Timeout.Infinite, ct);
            return new(0, "", "");
        };
        var next = await ReviewAsync(client, AnalysisPath);
        await PostAsync(client, next + "/submit", next);
        await app.StopAsync();
        Assert.Equal(("Failed", "Submission interrupted by server shutdown. Check GitHub before starting a new review; the external task may have been created. This confirmation will not retry."),
            (Submissions(app).Find(Id(next))!.State, Submissions(app).Find(Id(next))!.Message));
    }

    [Fact]
    public async Task TrackingFailure_RetainsReturnedSession_AndNeverResubmits()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var path = await ReviewAsync(client, AnalysisPath);
        Runtime(app).Database.WithCommand(command =>
        {
            command.CommandText = "DROP TABLE agent_tasks";
            command.ExecuteNonQuery();
        });
        await PostAsync(client, path + "/submit", path);
        await Submissions(app).WaitAsync(Id(path));
        var entry = Submissions(app).Find(Id(path))!;
        Assert.Equal(("Failed", Session), (entry.State, entry.SessionId));
        Assert.Equal("""
            SQLite Error 1: 'no such table: agent_tasks'. The task was created, but Tiger tracking failed. Do not resubmit. This confirmation will not retry.
            """, entry.Message);
        await PostAsync(client, path + "/submit", path);
        Assert.Equal("""
            agent-task
            create
            -F
            PROMPT_FILE
            -R
            dotnet/parser
            """, string.Join("\n", _calls), ignoreLineEndingDifferences: true);
    }

    [Theory]
    [InlineData("/agents/compose/analysis/alpha/wrong/10", 404)]
    [InlineData("/agents/compose/analysis/alpha/public/11", 404)]
    [InlineData("/agents/compose/test/alpha/public/100/99?name=Foo", 404)]
    [InlineData("/agents/submissions/missing", 409)]
    public async Task MissingContexts_AndExpiredReviews_AreExplicit(string path, int status)
    {
        await using var app = await StartAsync();
        var response = await WebShellTests.CreateClient(app).GetAsync(path);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("", string.Join("\n", _calls));
    }

    [Theory]
    [InlineData("")]
    [InlineData("TfsRepository")]
    [InlineData("-R/other")]
    public async Task InvalidRepositories_AreUnavailable(string repository)
    {
        await using var app = await StartAsync();
        Runtime(app).Database.WithCommand(command =>
        {
            command.CommandText = "UPDATE builds SET repository_name = @repository";
            command.Parameters.AddWithValue("@repository", repository);
            command.ExecuteNonQuery();
        });
        var response = await WebShellTests.CreateClient(app).GetAsync(AnalysisPath);
        Assert.Equal("409\n" + Page("""
            <section class="state state-error"><h2>Task submission notice</h2><p>A GitHub owner/repository could not be resolved from this build. Task creation is unavailable.</p></section>
            """), await MainAsync(response));
        Assert.Equal("", string.Join("\n", _calls));
    }

    [Fact]
    public async Task ProtectedPosts_HeadAndUnsafeReturnPaths_DoNotSubmit()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        var head = await client.SendAsync(new(HttpMethod.Head, AnalysisPath));
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        var response = await client.PostAsync(AnalysisPath, new FormUrlEncodedContent([]));
        Assert.Equal((HttpStatusCode.Forbidden, "cross-origin request rejected\n"),
            (response.StatusCode, await response.Content.ReadAsStringAsync()));
        var page = await client.GetStringAsync(AnalysisPath + "?from=https://evil.example");
        Assert.Equal("/analysis/alpha/public/10", WebUtility.HtmlDecode(ReturnRegex().Match(page).Groups[1].Value));
        Assert.Equal("", string.Join("\n", _calls));
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex TokenRegex();
    [GeneratedRegex(@">\s+<")]
    private static partial Regex BetweenTagsRegex();
    [GeneratedRegex("/agents/submissions/[a-f0-9]{32}")]
    private static partial Regex SubmissionRegex();
    [GeneratedRegex("<pre class=\"source\">(.*?)</pre>", RegexOptions.Singleline)]
    private static partial Regex SourceRegex();
    [GeneratedRegex("<h2>Task submission notice</h2>\\s*<p>(.*?)</p>", RegexOptions.Singleline)]
    private static partial Regex NoticeRegex();
    [GeneratedRegex("<h2>Task submission: Failed</h2>\\s*<p>(.*?)</p>", RegexOptions.Singleline)]
    private static partial Regex StatusMessageRegex();
    [GeneratedRegex("name=\"from\" value=\"([^\"]+)\"")]
    private static partial Regex ReturnRegex();
}
