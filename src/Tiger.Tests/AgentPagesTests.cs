using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tiger.Dashboard.Web;
using Xunit;

namespace Tiger.Tests;

public partial class AgentPagesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"tiger-agents-{Guid.NewGuid():N}");
    private readonly List<string> _calls = [];
    private string _state = "queued";
    private string _logs = "# Logs\n\nWorking **now**.\n";
    private const string Detail = "/agents/session-1";
    private const string SnapshotNotice = "<p>Live GitHub snapshots via gh; refresh manually for updates. Tiger origin is local tracking, not GitHub task state.</p>";
    private const string LogNotice = "<p>Logs are a live snapshot, not a stream. Refresh, view changes and full-log reads fetch a new snapshot.</p>";

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    private AgentTaskInfo TaskInfo(string? url = "https://github.com/dotnet/roslyn/pull/42") => new()
    {
        Id = "session-1",
        Name = "Fix <build>",
        State = _state,
        Repository = "dotnet/roslyn",
        PullRequestNumber = 42,
        PullRequestUrl = url,
        PullRequestState = "OPEN",
    };

    private async Task<WebApplication> StartAsync()
    {
        Directory.CreateDirectory(_directory);
        var context = new TigerContext(_directory, TigerEnvironment.CreateCredential(), null, new TigerConfig { Sources = [] });
        var app = ServeHost.Build(ServeHost.DefaultPort,
            _ => new TigerRuntime(context, lifecycle => lifecycle with { Start = () => { } }),
            web => web.UseTestServer());
        app.Services.GetRequiredService<AgentTasks>().Run = (arguments, _) =>
        {
            _calls.Add(string.Join(" ", arguments));
            var output = arguments[1] == "list" ? JsonSerializer.Serialize(new[] { TaskInfo() })
                : arguments[3] == "--log" ? _logs : JsonSerializer.Serialize(TaskInfo());
            return Task.FromResult(new AgentCommandResult(0, output, ""));
        };
        await app.StartAsync();
        return app;
    }

    private static string Normalize(string value) => BetweenTagsRegex().Replace(value.ReplaceLineEndings("\n").Trim(), "><");

    private static async Task<string> MainAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var main = body[body.IndexOf("<main>", StringComparison.Ordinal)..(body.IndexOf("</main>", StringComparison.Ordinal) + 7)];
        return $"{(int)response.StatusCode}\n{Normalize(main)}";
    }

    private static string Page(string body, bool detail = false, bool logs = false, bool source = false, string? title = null, bool showAll = false)
    {
        title ??= detail ? "Fix &lt;build&gt;" : "Agent tasks";
        var path = detail ? Detail + (logs ? "/logs" : "") : "/agents";
        return Normalize($"""
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
                <li><a href="/">Tiger</a></li>
                {(detail ? """<li><a href="/agents">Agents</a></li>""" : """<li aria-current="page">Agents</li>""")}
                {(detail ? logs ? $"""<li><a href="/agents/session-1">{title}</a></li><li aria-current="page">Logs</li>""" : $"""<li aria-current="page">{title}</li>""" : "")}
            </ol></nav>
            <h1>{title}{(logs ? " - Logs" : "")}</h1>
            <section class="state state-not-ready" id="agent-loading" hidden role="status"><h2>Loading agent tasks</h2>
                <p>Waiting for a live GitHub snapshot. Each gh command times out after 30 seconds.</p></section>
            <nav class="list-nav" aria-label="Agent task navigation">
                {(detail ? """<a href="/agents">All agent tasks</a>""" : "")}
                {(logs ? """<a href="/agents/session-1">Task detail</a>""" : "")}
                <a href="{path}{(source ? "?view=source" : showAll ? "?show=all" : "")}">Refresh</a>
            </nav>
            {SnapshotNotice}
            {body}
            </main>
            """);
    }

    private static string FilterForm(bool showAll) => $"""
        <form class="agent-filter" method="get" action="/agents" id="agent-filter">
            <label><input type="checkbox" name="show" value="all"{(showAll ? " checked" : "")} /> Show all agent tasks</label>
            <button type="submit" id="agent-filter-apply">Apply</button></form>
        """;

    private static string ListBody(string state, string origin = "Not tracked by Tiger", bool showAll = true) => FilterForm(showAll) + $"""
        {(showAll
            ? "<p>Latest 1 task(s), limited to 30. Only tasks returned by GitHub are listed.</p>"
            : "<p>Showing 1 task(s) submitted from Tiger among the latest 1 returned by GitHub, limited to 30.</p>")}
        <table class="data-table wrap"><thead><tr><th>Task</th><th>GitHub state</th><th>Repository</th><th>Pull request</th><th>Tiger origin</th></tr></thead>
            <tbody><tr><td><a href="/agents/session-1">Fix &lt;build&gt;</a></td><td>{state}</td><td>dotnet/roslyn</td>
                <td><a href="https://github.com/dotnet/roslyn/pull/42" target="_blank" rel="noopener noreferrer">PR #42</a></td><td>{origin}</td>
            </tr></tbody></table>
        """;

    private static readonly string NoTigerTasksBody = FilterForm(showAll: false) + """
        <section class="state state-empty"><h2>No Tiger agent tasks</h2>
            <p>None of the latest 1 task(s) returned by GitHub were submitted from Tiger. Select Show all agent tasks to see them.</p></section>
        """;

    private static string DetailBody(string state, string origin = "Not tracked by Tiger", bool safe = true) => $"""
        <dl class="fields"><dt>Name</dt><dd>Fix &lt;build&gt;</dd><dt>GitHub state</dt><dd>{state}</dd>
            <dt>Repository</dt><dd>dotnet/roslyn</dd><dt>Session</dt><dd>session-1</dd>
            <dt>Created</dt><dd>-</dd><dt>Updated</dt><dd>-</dd>
            <dt>Pull request</dt><dd>{(safe ? """<a href="https://github.com/dotnet/roslyn/pull/42" target="_blank" rel="noopener noreferrer">Open PR</a>""" : "Link unavailable")}<span> #42</span><span> (OPEN)</span></dd>
            <dt>Tiger origin</dt><dd>{origin}</dd></dl>
        <p><a href="/agents/session-1/logs">View logs</a></p>
        """;

    [Fact]
    public async Task List_RefreshesEveryState_AndQueriesTigerTrackingSeparately()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        foreach (var state in new[] { "queued", "waiting", "in_progress", "completed", "cancelled", "failed", "future_state" })
        {
            _state = state;
            var response = await client.GetAsync("/agents?show=all");
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            Assert.Equal("200\n" + Page(ListBody(state), showAll: true), await MainAsync(response));
        }
        Assert.Equal("200\n" + Page(NoTigerTasksBody), await MainAsync(await client.GetAsync("/agents")));
        var runtime = app.Services.GetRequiredService<TigerRuntimeHostedService>().Runtime!;
        runtime.Database.InsertAgentTask("SESSION-1", "dotnet/roslyn", null, null);
        runtime.Database.InsertAgentTask("not-returned-by-gh", "dotnet/runtime", null, null);
        Assert.Equal("200\n" + Page(ListBody("future_state", "Submitted from Tiger", showAll: false)), await MainAsync(await client.GetAsync("/agents")));
        Assert.Equal("200\n" + Page(ListBody("future_state", "Submitted from Tiger"), showAll: true), await MainAsync(await client.GetAsync("/agents?show=all")));
        Assert.Equal(string.Join("\n", Enumerable.Repeat(
            $"agent-task list --json {AgentTasks.Fields} --limit 30", 10)), string.Join("\n", _calls));
    }

    [Fact]
    public async Task Detail_Refreshes_LinksPrInClient_AndRejectsUnsafePrUrls()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        Assert.Equal("200\n" + Page(DetailBody("queued"), detail: true), await MainAsync(await client.GetAsync(Detail)));
        _state = "completed";
        app.Services.GetRequiredService<TigerRuntimeHostedService>().Runtime!.Database.InsertAgentTask("session-1", "dotnet/roslyn", null, null);
        Assert.Equal("200\n" + Page(DetailBody("completed", "Submitted from Tiger"), detail: true), await MainAsync(await client.GetAsync(Detail)));
        app.Services.GetRequiredService<AgentTasks>().Run = (_, _) =>
            Task.FromResult(new AgentCommandResult(0, JsonSerializer.Serialize(TaskInfo("javascript:alert(1)")), ""));
        Assert.Equal("200\n" + Page(DetailBody("completed", "Submitted from Tiger", safe: false), detail: true), await MainAsync(await client.GetAsync(Detail)));
        Assert.Equal($"""
            agent-task view session-1 --json {AgentTasks.Fields}
            agent-task view session-1 --json {AgentTasks.Fields}
            """, string.Join("\n", _calls), ignoreLineEndingDifferences: true);
    }

    private static string LogBody(string content, bool source = false, bool large = false) => LogNotice + $"""
        <p><a href="/agents/session-1/logs?download=1">Read full log</a></p>
        <nav class="list-nav" aria-label="Document view"><a href="/agents/session-1/logs?view={(source ? "rendered" : "source")}">{(source ? "Rendered" : "Source")}</a></nav>
        {(large ? """<p class="notice" role="status">Only the first 10,000 characters are shown. Use the full log link to read the rest.</p>""" : "")}
        {content}
        """;

    [Fact]
    public async Task Logs_RenderSafely_Refresh_Source_FullContent_AndDisplayCap()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        Assert.Equal("200\n" + Page(LogBody("""
            <div class="markdown"><h1>Logs</h1>
            <p>Working <strong>now</strong>.</p>
            </div>
            """), detail: true, logs: true), await MainAsync(await client.GetAsync(Detail + "/logs")));
        _logs = "<script>bad</script>\n[bad](javascript:alert)\n";
        Assert.Equal("200\n" + Page(LogBody("""
            <div class="markdown"><p>&lt;script&gt;bad&lt;/script&gt;
            bad</p>
            </div>
            """), detail: true, logs: true), await MainAsync(await client.GetAsync(Detail + "/logs")));
        Assert.Equal("200\n" + Page(LogBody("""
            <pre class="source">&lt;script&gt;bad&lt;/script&gt;&#xA;[bad](javascript:alert)&#xA;</pre>
            """, source: true), detail: true, logs: true, source: true), await MainAsync(await client.GetAsync(Detail + "/logs?view=source")));
        _logs = new string('a', 10_000) + "TAIL";
        Assert.Equal("200\n" + Page(LogBody("<pre class=\"source\">" + new string('a', 10_000) + "</pre>", source: true, large: true),
            detail: true, logs: true, source: true), await MainAsync(await client.GetAsync(Detail + "/logs?view=source")));
        var full = await client.GetAsync(Detail + "/logs?download=1");
        Assert.Equal("text/plain; charset=utf-8", full.Content.Headers.ContentType?.ToString());
        Assert.Equal("no-store", full.Headers.CacheControl?.ToString());
        Assert.Equal(_logs, await full.Content.ReadAsStringAsync());
        Assert.Equal(string.Join("\n", Enumerable.Repeat($"""
            agent-task view session-1 --json {AgentTasks.Fields}
            agent-task view session-1 --log -R dotnet/roslyn
            """, 5)), string.Join("\n", _calls), ignoreLineEndingDifferences: true);
    }

    [Fact]
    public async Task EmptyTasks_EmptyLogs_AndMissingTask_AreDistinct()
    {
        await using var app = await StartAsync();
        var client = WebShellTests.CreateClient(app);
        _logs = "";
        Assert.Equal("200\n" + Page(LogNotice + """
            <section class="state state-empty"><h2>No logs available</h2><p>GitHub returned no log content for this task.</p></section>
            """, detail: true, logs: true), await MainAsync(await client.GetAsync(Detail + "/logs")));
        app.Services.GetRequiredService<AgentTasks>().Run = (_, _) => Task.FromResult(new AgentCommandResult(0, "[]", ""));
        Assert.Equal("200\n" + Page("""
            <section class="state state-empty"><h2>No agent tasks</h2><p>GitHub returned no tasks for the current gh account.</p></section>
            """), await MainAsync(await client.GetAsync("/agents")));
        app.Services.GetRequiredService<AgentTasks>().Run = (_, _) => Task.FromResult(new AgentCommandResult(0, "null", ""));
        Assert.Equal("404\n" + Page("""
            <section class="state state-not-found"><h2>Agent tasks unavailable</h2><p class="wrap">This agent task was not found. It may have been removed or may no longer be accessible.</p></section>
            """, detail: true, title: "session-1"), await MainAsync(await client.GetAsync(Detail)));
    }

    [Theory]
    [InlineData("auth", "gh agent-task failed (exit 4). Run gh auth login on the server.")]
    [InlineData("unsupported", "gh agent-task failed (exit 1). unknown command agent-task")]
    [InlineData("invalid", "gh returned invalid agent task data. Check your GitHub CLI version and agent-task support.")]
    [InlineData("null", "gh returned invalid agent task data. Check your GitHub CLI version and agent-task support.")]
    [InlineData("missing", "Could not start gh. Install the GitHub CLI and make it available on the Tiger server&#x27;s PATH.")]
    public async Task ToolFailures_AreErrors_NotEmptyLists(string failure, string message)
    {
        await using var app = await StartAsync();
        var tasks = app.Services.GetRequiredService<AgentTasks>();
        tasks.Run = failure == "missing"
            ? (arguments, ct) => AgentTasks.RunProcessAsync(Path.Combine(_directory, "missing-gh"), arguments, ct)
            : (_, _) => Task.FromResult(failure switch
            {
                "auth" => new AgentCommandResult(4, "", "Run gh auth login on the server."),
                "unsupported" => new AgentCommandResult(1, "", "unknown command agent-task"),
                "null" => new AgentCommandResult(0, "null", ""),
                _ => new AgentCommandResult(0, "not json", ""),
            });
        Assert.Equal("502\n" + Page($"""
            <section class="state state-error"><h2>Agent tasks unavailable</h2><p class="wrap">{message}</p></section>
            """), await MainAsync(await WebShellTests.CreateClient(app).GetAsync("/agents")));
    }

    [Theory]
    [InlineData("/agents", "[null]")]
    [InlineData("/agents", "[{}]")]
    [InlineData("/agents", """[{"id":"--web"}]""")]
    [InlineData(Detail, """{"id":"different-session"}""")]
    public async Task InvalidIdentities_AreExplicitErrors(string path, string json)
    {
        await using var app = await StartAsync();
        app.Services.GetRequiredService<AgentTasks>().Run = (_, _) => Task.FromResult(new AgentCommandResult(0, json, ""));
        Assert.Equal("502\n" + Page("""
            <section class="state state-error"><h2>Agent tasks unavailable</h2><p class="wrap">gh returned invalid agent task data. Check your GitHub CLI version and agent-task support.</p></section>
            """, detail: path == Detail, title: path == Detail ? "session-1" : null),
            await MainAsync(await WebShellTests.CreateClient(app).GetAsync(path)));
    }

    [Fact]
    public async Task MissingRepository_DoesNotRequestLogsForAGuessedRepository()
    {
        await using var app = await StartAsync();
        app.Services.GetRequiredService<AgentTasks>().Run = (arguments, _) =>
        {
            _calls.Add(string.Join(" ", arguments));
            var task = TaskInfo();
            task.Repository = null;
            return Task.FromResult(new AgentCommandResult(0, JsonSerializer.Serialize(task), ""));
        };
        Assert.Equal("502\n" + Page("""
            <section class="state state-error"><h2>Agent tasks unavailable</h2><p class="wrap">GitHub did not return a repository for this task, so logs cannot be requested.</p></section>
            """, detail: true, logs: true), await MainAsync(await WebShellTests.CreateClient(app).GetAsync(Detail + "/logs")));
        Assert.Equal($"agent-task view session-1 --json {AgentTasks.Fields}", string.Join("\n", _calls));
    }

    [Fact]
    public async Task LogFailures_AreExplicit_AndArgumentsCannotBecomeShellCommands()
    {
        await using var app = await StartAsync();
        var tasks = app.Services.GetRequiredService<AgentTasks>();
        tasks.Run = (arguments, _) =>
        {
            _calls.Add(string.Join("|", arguments));
            return Task.FromResult(arguments[3] == "--log" ? new AgentCommandResult(1, "", "<denied>")
                : new AgentCommandResult(0, JsonSerializer.Serialize(TaskInfo()), ""));
        };
        var client = WebShellTests.CreateClient(app);
        Assert.Equal("502\n" + Page("""
            <section class="state state-error"><h2>Agent tasks unavailable</h2><p class="wrap">gh agent-task failed (exit 1). &lt;denied&gt;</p></section>
            """, detail: true, logs: true), await MainAsync(await client.GetAsync(Detail + "/logs")));
        Assert.Equal($"""
            agent-task|view|session-1|--json|{AgentTasks.Fields}
            agent-task|view|session-1|--log|-R|dotnet/roslyn
            """, string.Join("\n", _calls), ignoreLineEndingDifferences: true);
        foreach (var path in new[] { "/agents/--web", "/agents/bad%20id", "/agents/session-1/unknown" })
        {
            Assert.Equal(404, (int)(await client.GetAsync(path)).StatusCode);
        }
        Assert.Equal(2, _calls.Count);
    }

    [Fact]
    public async Task PendingRequest_DoesNotReturnFalseEmpty_AndHeadWorks()
    {
        await using var app = await StartAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<AgentCommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Services.GetRequiredService<AgentTasks>().Run = (_, _) =>
        {
            entered.SetResult();
            return release.Task;
        };
        var client = WebShellTests.CreateClient(app);
        var request = client.GetAsync("/agents");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(request.IsCompleted);
        release.SetResult(new(0, "[]", ""));
        Assert.Equal("200\n" + Page("""
            <section class="state state-empty"><h2>No agent tasks</h2><p>GitHub returned no tasks for the current gh account.</p></section>
            """), await MainAsync(await request));
        app.Services.GetRequiredService<AgentTasks>().Run = (_, _) => Task.FromResult(new AgentCommandResult(0, "[]", ""));
        Assert.Equal(200, (int)(await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/agents"))).StatusCode);
    }

    [GeneratedRegex(@">\s+<")]
    private static partial Regex BetweenTagsRegex();
}
