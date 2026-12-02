using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tiger.Web;
using Xunit;

namespace Tiger.Tests;

/// <summary>
/// CP13 Configuration area (CFG-1/CFG-2): display, validated edits persisted to a test
/// config.json, backfill signaling, stale/duplicate/external edits and removal confirmation.
/// </summary>
public partial class ConfigurationPagesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"tiger-config-web-{Guid.NewGuid():N}");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private string ConfigPath => TigerConfig.GetConfigPath(_directory);

    private static TigerConfig SampleConfig() => new()
    {
        PollIntervalSeconds = 120,
        BackfillDays = 7,
        Sources =
        [
            new AzdoSource { Organization = "dnceng-public", Project = "public", Repositories = ["dotnet/roslyn", "dotnet/runtime"] },
            new AzdoSource { Organization = "dnceng", Project = "internal", RepositoryType = AzdoRepositoryTypes.TfsGit, Repositories = [] },
        ],
    };

    private async Task<WebApplication> StartAsync(TigerConfig config, bool saveFile = true)
    {
        Directory.CreateDirectory(_directory);
        if (saveFile)
        {
            config.Save(_directory);
        }

        var context = new TigerContext(_directory, TigerUtils.CreateCredential(), null, config);
        var app = ServeHost.Build(ServeHost.DefaultPort,
            _ => new TigerRuntime(context, lifecycle => lifecycle with { Start = () => { } }),
            web => web.UseTestServer());
        await app.StartAsync();
        return app;
    }

    private static TigerRuntime Runtime(WebApplication app) => app.Services.GetRequiredService<TigerRuntimeHostedService>().Runtime!;

    private static string Html(string value) => BetweenTagsRegex().Replace(value.ReplaceLineEndings("\n").Trim(), "");

    private async Task<string> MainAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var main = body[body.IndexOf("<main>", StringComparison.Ordinal)..(body.IndexOf("</main>", StringComparison.Ordinal) + 7)];
        main = TokenRegex().Replace(main, "value=\"TOKEN\"");
        main = RevisionRegex().Replace(main, "${prefix}REV");
        main = main.Replace(ConfigPath, "DATA/config.json");
        return $"{(int)response.StatusCode}\n{Html(main)}";
    }

    private static async Task<(string Body, string Cookie)> GetFormAsync(HttpClient client, string path = "/config")
    {
        var response = await client.GetAsync(path);
        return (await response.Content.ReadAsStringAsync(), response.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
    }

    private static HttpRequestMessage Post(string path, (string Body, string Cookie) form, Dictionary<string, string> fields, string? revision = null)
    {
        fields["__RequestVerificationToken"] = HiddenTokenRegex().Match(form.Body).Groups["value"].Value;
        fields["revision"] = revision ?? HiddenRevisionRegex().Match(form.Body).Groups["value"].Value;
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", form.Cookie);
        request.Headers.Add("Origin", "http://127.0.0.1:5199");
        return request;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string path, Dictionary<string, string> fields, string? revision = null) =>
        await client.SendAsync(Post(path, await GetFormAsync(client), fields, revision));

    private static string Location(HttpResponseMessage response) =>
        $"{(int)response.StatusCode} {NoticeIdRegex().Replace(response.Headers.Location?.OriginalString ?? "(none)", "ID")}";

    private string ConfigFile() => File.ReadAllText(ConfigPath).ReplaceLineEndings("\n");

    [Fact]
    public async Task Index_ShowsSettingsSourcesRepositoriesAndAllRepositories()
    {
        await using var app = await StartAsync(SampleConfig());

        var response = await WebShellTests.CreateClient(app).GetAsync("/config");

        Assert.Equal("no-store, no-cache", response.Headers.CacheControl?.ToString());
        Assert.Equal(Html("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
            <li><a href="/">Tiger</a></li><li aria-current="page">Configuration</li></ol></nav>
            <h1>Configuration</h1>
            <table class="data-table"><tbody>
            <tr><th scope="row">Config file</th><td class="mono wrap">DATA/config.json</td></tr>
            <tr><th scope="row">Poll interval</th><td>120s</td></tr>
            <tr><th scope="row">Ingestion window</th><td>7 days</td></tr></tbody>
            </table>
            <p class="secondary">Poll interval and ingestion window are read-only here: edit config.json and restart <code>tiger serve</code> to change them. Source changes are saved to config.json immediately, used by the running poller and backfill on their next pass, and request a full-window backfill.</p>
            <h2>Sources</h2>
            <section class="config-source">
            <h3>dnceng-public / public <span class="secondary">(GitHub)</span></h3>
            <ul>
            <li><span class="mono">dotnet/roslyn</span><a href="/config/remove-repository?organization=dnceng-public&amp;project=public&amp;repository=dotnet%2Froslyn&amp;revision=REV">Remove</a></li>
            <li><span class="mono">dotnet/runtime</span><a href="/config/remove-repository?organization=dnceng-public&amp;project=public&amp;repository=dotnet%2Fruntime&amp;revision=REV">Remove</a></li>
            </ul>
            <div class="filter-fields">
            <form method="post" action="/config/repositories">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="dnceng-public" />
            <input type="hidden" name="project" value="public" />
            <label>Repository (e.g. dotnet/roslyn): <input name="repository" required maxlength="256" /></label>
            <button type="submit">Add repository</button>
            </form>
            <form method="post" action="/config/repository-type">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="dnceng-public" />
            <input type="hidden" name="project" value="public" />
            <label>Repository type <select name="repositoryType"><option value="GitHub" selected>GitHub</option><option value="TfsGit">TfsGit</option></select></label>
            <button type="submit">Set type</button>
            </form>
            </div>
            <p><a href="/config/delete-source?organization=dnceng-public&amp;project=public&amp;revision=REV">Delete source</a></p>
            </section>
            <section class="config-source">
            <h3>dnceng / internal <span class="secondary">(TfsGit)</span></h3>
            <p>All repositories. Adding a repository limits this source to the listed repositories.</p>
            <div class="filter-fields">
            <form method="post" action="/config/repositories">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="dnceng" />
            <input type="hidden" name="project" value="internal" />
            <label>Repository name or ID: <input name="repository" required maxlength="256" /></label>
            <button type="submit">Add repository</button>
            </form>
            <form method="post" action="/config/repository-type">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="dnceng" />
            <input type="hidden" name="project" value="internal" />
            <label>Repository type <select name="repositoryType"><option value="GitHub">GitHub</option><option value="TfsGit" selected>TfsGit</option></select></label>
            <button type="submit">Set type</button>
            </form>
            </div>
            <p><a href="/config/delete-source?organization=dnceng&amp;project=internal&amp;revision=REV">Delete source</a></p>
            </section>
            <h2>Add source</h2>
            <div class="filter-fields">
            <form method="post" action="/config/sources">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <label>Organization <input name="organization" required maxlength="256" placeholder="dnceng-public" /></label>
            <label>Project <input name="project" required maxlength="256" placeholder="public" /></label>
            <label>Repository type <select name="repositoryType"><option value="GitHub" selected>GitHub</option><option value="TfsGit">TfsGit</option></select></label>
            <button type="submit">Add source</button>
            </form>
            </div>
            <p class="secondary">A new source monitors all repositories until you add one.</p>
            </main>
            """), await MainAsync(response));
    }

    [Fact]
    public async Task Index_WithoutSources_ShowsEmptyStateAndAddSourceForm()
    {
        await using var app = await StartAsync(new TigerConfig { Sources = [] }, saveFile: false);

        var response = await WebShellTests.CreateClient(app).GetAsync("/config");

        Assert.Equal(Html("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
            <li><a href="/">Tiger</a></li><li aria-current="page">Configuration</li></ol></nav>
            <h1>Configuration</h1>
            <table class="data-table"><tbody>
            <tr><th scope="row">Config file</th><td class="mono wrap">DATA/config.json</td></tr>
            <tr><th scope="row">Poll interval</th><td>300s</td></tr>
            <tr><th scope="row">Ingestion window</th><td>14 days</td></tr></tbody>
            </table>
            <p class="secondary">Poll interval and ingestion window are read-only here: edit config.json and restart <code>tiger serve</code> to change them. Source changes are saved to config.json immediately, used by the running poller and backfill on their next pass, and request a full-window backfill.</p>
            <h2>Sources</h2>
            <section class="state state-empty">
            <h2>No sources configured</h2>
            <p>Tiger polls no builds until you add a source.</p>
            </section>
            <h2>Add source</h2>
            <div class="filter-fields">
            <form method="post" action="/config/sources">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <label>Organization <input name="organization" required maxlength="256" placeholder="dnceng-public" /></label>
            <label>Project <input name="project" required maxlength="256" placeholder="public" /></label>
            <label>Repository type <select name="repositoryType"><option value="GitHub" selected>GitHub</option><option value="TfsGit">TfsGit</option></select></label>
            <button type="submit">Add source</button>
            </form>
            </div>
            <p class="secondary">A new source monitors all repositories until you add one.</p>
            </main>
            """), await MainAsync(response));
    }

    [Fact]
    public async Task Edits_PersistConfig_PublishToRuntime_AndRequestBackfillEachTime()
    {
        await using var app = await StartAsync(SampleConfig());
        var client = WebShellTests.CreateClient(app);
        var runtime = Runtime(app);
        var results = new List<string> { $"queued {runtime.Backfill.QueuedRequests}" };

        async Task Step(string path, Dictionary<string, string> fields)
        {
            var response = await SendAsync(client, path, fields);
            results.Add($"{path} -> {Location(response)}; queued {runtime.Backfill.QueuedRequests}");
        }

        await Step("/config/sources", new() { ["organization"] = "  contoso ", ["project"] = " tools ", ["repositoryType"] = "tfsgit" });
        await Step("/config/repositories", new() { ["organization"] = "contoso", ["project"] = "tools", ["repository"] = " Tools-Repo " });
        await Step("/config/repositories", new() { ["organization"] = "DNCENG-PUBLIC", ["project"] = "Public", ["repository"] = "dotnet/aspnetcore" });
        await Step("/config/repository-type", new() { ["organization"] = "dnceng", ["project"] = "internal", ["repositoryType"] = "GitHub" });
        await Step("/config/sources/delete", new() { ["organization"] = "dnceng", ["project"] = "internal" });
        await Step("/config/repositories/remove", new() { ["organization"] = "dnceng-public", ["project"] = "public", ["repository"] = "dotnet/runtime" });

        var last = await SendAsync(client, "/config/repositories/remove", new() { ["organization"] = "contoso", ["project"] = "tools", ["repository"] = "Tools-Repo" });
        var notice = await client.GetAsync(last.Headers.Location!.OriginalString);

        Assert.Equal(WebShellTests.Expected("""
            queued 1
            /config/sources -> 302 /config?change=ID; queued 2
            /config/repositories -> 302 /config?change=ID; queued 3
            /config/repositories -> 302 /config?change=ID; queued 4
            /config/repository-type -> 302 /config?change=ID; queued 5
            /config/sources/delete -> 302 /config?change=ID; queued 6
            /config/repositories/remove -> 302 /config?change=ID; queued 7
            """), string.Join("\n", results));
        Assert.Equal(8, runtime.Backfill.QueuedRequests);
        Assert.Equal(WebShellTests.Expected("""
            {
              "pollIntervalSeconds": 120,
              "backfillDays": 7,
              "sources": [
                {
                  "organization": "dnceng-public",
                  "project": "public",
                  "repositoryType": "GitHub",
                  "repositories": [
                    "dotnet/roslyn",
                    "dotnet/aspnetcore"
                  ]
                },
                {
                  "organization": "contoso",
                  "project": "tools",
                  "repositoryType": "TfsGit",
                  "repositories": []
                }
              ]
            }
            """), ConfigFile());
        Assert.Equal(File.ReadAllText(ConfigPath), System.Text.Json.JsonSerializer.Serialize(runtime.Config, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Assert.Equal(Html("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
            <li><a href="/">Tiger</a></li><li aria-current="page">Configuration</li></ol></nav>
            <h1>Configuration</h1>
            <section class="notice" role="status">
            <h2>Configuration change</h2>
            <p>Removed Tools-Repo from contoso/tools; it now monitors all repositories. Saved to config.json and requested a full-window backfill; the running poller and backfill use the change on their next pass.</p>
            </section>
            <table class="data-table"><tbody>
            <tr><th scope="row">Config file</th><td class="mono wrap">DATA/config.json</td></tr>
            <tr><th scope="row">Poll interval</th><td>120s</td></tr>
            <tr><th scope="row">Ingestion window</th><td>7 days</td></tr></tbody>
            </table>
            <p class="secondary">Poll interval and ingestion window are read-only here: edit config.json and restart <code>tiger serve</code> to change them. Source changes are saved to config.json immediately, used by the running poller and backfill on their next pass, and request a full-window backfill.</p>
            <h2>Sources</h2>
            <section class="config-source">
            <h3>dnceng-public / public <span class="secondary">(GitHub)</span></h3>
            <ul>
            <li><span class="mono">dotnet/roslyn</span><a href="/config/remove-repository?organization=dnceng-public&amp;project=public&amp;repository=dotnet%2Froslyn&amp;revision=REV">Remove</a></li>
            <li><span class="mono">dotnet/aspnetcore</span><a href="/config/remove-repository?organization=dnceng-public&amp;project=public&amp;repository=dotnet%2Faspnetcore&amp;revision=REV">Remove</a></li>
            </ul>
            <div class="filter-fields">
            <form method="post" action="/config/repositories">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="dnceng-public" />
            <input type="hidden" name="project" value="public" />
            <label>Repository (e.g. dotnet/roslyn): <input name="repository" required maxlength="256" /></label>
            <button type="submit">Add repository</button>
            </form>
            <form method="post" action="/config/repository-type">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="dnceng-public" />
            <input type="hidden" name="project" value="public" />
            <label>Repository type <select name="repositoryType"><option value="GitHub" selected>GitHub</option><option value="TfsGit">TfsGit</option></select></label>
            <button type="submit">Set type</button>
            </form>
            </div>
            <p><a href="/config/delete-source?organization=dnceng-public&amp;project=public&amp;revision=REV">Delete source</a></p>
            </section>
            <section class="config-source">
            <h3>contoso / tools <span class="secondary">(TfsGit)</span></h3>
            <p>All repositories. Adding a repository limits this source to the listed repositories.</p>
            <div class="filter-fields">
            <form method="post" action="/config/repositories">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="contoso" />
            <input type="hidden" name="project" value="tools" />
            <label>Repository name or ID: <input name="repository" required maxlength="256" /></label>
            <button type="submit">Add repository</button>
            </form>
            <form method="post" action="/config/repository-type">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="contoso" />
            <input type="hidden" name="project" value="tools" />
            <label>Repository type <select name="repositoryType"><option value="GitHub">GitHub</option><option value="TfsGit" selected>TfsGit</option></select></label>
            <button type="submit">Set type</button>
            </form>
            </div>
            <p><a href="/config/delete-source?organization=contoso&amp;project=tools&amp;revision=REV">Delete source</a></p>
            </section>
            <h2>Add source</h2>
            <div class="filter-fields">
            <form method="post" action="/config/sources">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <label>Organization <input name="organization" required maxlength="256" placeholder="dnceng-public" /></label>
            <label>Project <input name="project" required maxlength="256" placeholder="public" /></label>
            <label>Repository type <select name="repositoryType"><option value="GitHub" selected>GitHub</option><option value="TfsGit">TfsGit</option></select></label>
            <button type="submit">Add source</button>
            </form>
            </div>
            <p class="secondary">A new source monitors all repositories until you add one.</p>
            </main>
            """), await MainAsync(notice));
    }

    [Fact]
    public async Task InvalidInput_IsRejectedWithRetainedDraft_AndNothingSaved()
    {
        await using var app = await StartAsync(SampleConfig());
        var client = WebShellTests.CreateClient(app);
        var before = ConfigFile();

        var response = await SendAsync(client, "/config/repositories", new() { ["organization"] = "dnceng-public", ["project"] = "public", ["repository"] = " roslyn " });

        Assert.Equal(Html("""
            400
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
            <li><a href="/">Tiger</a></li><li aria-current="page">Configuration</li></ol></nav>
            <h1>Configuration</h1>
            <section class="state state-error">
            <h2>Configuration notice</h2>
            <p>GitHub repositories must be owner/name, for example dotnet/roslyn.</p>
            </section>
            <table class="data-table"><tbody>
            <tr><th scope="row">Config file</th><td class="mono wrap">DATA/config.json</td></tr>
            <tr><th scope="row">Poll interval</th><td>120s</td></tr>
            <tr><th scope="row">Ingestion window</th><td>7 days</td></tr></tbody>
            </table>
            <p class="secondary">Poll interval and ingestion window are read-only here: edit config.json and restart <code>tiger serve</code> to change them. Source changes are saved to config.json immediately, used by the running poller and backfill on their next pass, and request a full-window backfill.</p>
            <h2>Sources</h2>
            <section class="config-source">
            <h3>dnceng-public / public <span class="secondary">(GitHub)</span></h3>
            <ul>
            <li><span class="mono">dotnet/roslyn</span><a href="/config/remove-repository?organization=dnceng-public&amp;project=public&amp;repository=dotnet%2Froslyn&amp;revision=REV">Remove</a></li>
            <li><span class="mono">dotnet/runtime</span><a href="/config/remove-repository?organization=dnceng-public&amp;project=public&amp;repository=dotnet%2Fruntime&amp;revision=REV">Remove</a></li>
            </ul>
            <div class="filter-fields">
            <form method="post" action="/config/repositories">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="dnceng-public" />
            <input type="hidden" name="project" value="public" />
            <label>Repository (e.g. dotnet/roslyn): <input name="repository" required maxlength="256" value="roslyn" /></label>
            <button type="submit">Add repository</button>
            </form>
            <form method="post" action="/config/repository-type">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="dnceng-public" />
            <input type="hidden" name="project" value="public" />
            <label>Repository type <select name="repositoryType"><option value="GitHub" selected>GitHub</option><option value="TfsGit">TfsGit</option></select></label>
            <button type="submit">Set type</button>
            </form>
            </div>
            <p><a href="/config/delete-source?organization=dnceng-public&amp;project=public&amp;revision=REV">Delete source</a></p>
            </section>
            <section class="config-source">
            <h3>dnceng / internal <span class="secondary">(TfsGit)</span></h3>
            <p>All repositories. Adding a repository limits this source to the listed repositories.</p>
            <div class="filter-fields">
            <form method="post" action="/config/repositories">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="dnceng" />
            <input type="hidden" name="project" value="internal" />
            <label>Repository name or ID: <input name="repository" required maxlength="256" /></label>
            <button type="submit">Add repository</button>
            </form>
            <form method="post" action="/config/repository-type">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="dnceng" />
            <input type="hidden" name="project" value="internal" />
            <label>Repository type <select name="repositoryType"><option value="GitHub">GitHub</option><option value="TfsGit" selected>TfsGit</option></select></label>
            <button type="submit">Set type</button>
            </form>
            </div>
            <p><a href="/config/delete-source?organization=dnceng&amp;project=internal&amp;revision=REV">Delete source</a></p>
            </section>
            <h2>Add source</h2>
            <div class="filter-fields">
            <form method="post" action="/config/sources">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <label>Organization <input name="organization" required maxlength="256" placeholder="dnceng-public" /></label>
            <label>Project <input name="project" required maxlength="256" placeholder="public" /></label>
            <label>Repository type <select name="repositoryType"><option value="GitHub" selected>GitHub</option><option value="TfsGit">TfsGit</option></select></label>
            <button type="submit">Add source</button>
            </form>
            </div>
            <p class="secondary">A new source monitors all repositories until you add one.</p>
            </main>
            """), await MainAsync(response));
        Assert.Equal(before, ConfigFile());
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task InvalidAddSource_RetainsTypedValues()
    {
        await using var app = await StartAsync(new TigerConfig { Sources = [] }, saveFile: false);
        var client = WebShellTests.CreateClient(app);

        var response = await SendAsync(client, "/config/sources", new() { ["organization"] = "a/b", ["project"] = "p\"<x>", ["repositoryType"] = "TfsGit" });

        Assert.Equal(Html("""
            400
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
            <li><a href="/">Tiger</a></li><li aria-current="page">Configuration</li></ol></nav>
            <h1>Configuration</h1>
            <section class="state state-error">
            <h2>Configuration notice</h2>
            <p>Organization must be 256 characters or fewer and cannot contain control characters, &#x27;/&#x27; or &#x27;\&#x27;.</p>
            </section>
            <table class="data-table"><tbody>
            <tr><th scope="row">Config file</th><td class="mono wrap">DATA/config.json</td></tr>
            <tr><th scope="row">Poll interval</th><td>300s</td></tr>
            <tr><th scope="row">Ingestion window</th><td>14 days</td></tr></tbody>
            </table>
            <p class="secondary">Poll interval and ingestion window are read-only here: edit config.json and restart <code>tiger serve</code> to change them. Source changes are saved to config.json immediately, used by the running poller and backfill on their next pass, and request a full-window backfill.</p>
            <h2>Sources</h2>
            <section class="state state-empty">
            <h2>No sources configured</h2>
            <p>Tiger polls no builds until you add a source.</p>
            </section>
            <h2>Add source</h2>
            <div class="filter-fields">
            <form method="post" action="/config/sources">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <label>Organization <input name="organization" required maxlength="256" placeholder="dnceng-public" value="a/b" /></label>
            <label>Project <input name="project" required maxlength="256" placeholder="public" value="p&quot;&lt;x&gt;" /></label>
            <label>Repository type <select name="repositoryType"><option value="GitHub">GitHub</option><option value="TfsGit" selected>TfsGit</option></select></label>
            <button type="submit">Add source</button>
            </form>
            </div>
            <p class="secondary">A new source monitors all repositories until you add one.</p>
            </main>
            """), await MainAsync(response));
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public async Task Conflicts_DuplicateStaleAndExternalEdits_AreRefusedWithoutSaving()
    {
        await using var app = await StartAsync(SampleConfig());
        var client = WebShellTests.CreateClient(app);
        var before = ConfigFile();
        var results = new List<string>();

        async Task Step(string label, string path, Dictionary<string, string> fields, string? revision = null)
        {
            var response = await SendAsync(client, path, fields, revision);
            var main = await MainAsync(response);
            results.Add($"{label}: {main.Split('\n')[0]} {ErrorRegex().Match(main).Groups["error"].Value}");
        }

        await Step("duplicate source", "/config/sources", new() { ["organization"] = "DNCENG-public", ["project"] = "PUBLIC", ["repositoryType"] = "GitHub" });
        await Step("duplicate repository", "/config/repositories", new() { ["organization"] = "dnceng-public", ["project"] = "public", ["repository"] = "DotNet/Roslyn" });
        await Step("missing repository", "/config/repositories/remove", new() { ["organization"] = "dnceng-public", ["project"] = "public", ["repository"] = "dotnet/nope" });
        await Step("missing source", "/config/sources/delete", new() { ["organization"] = "nope", ["project"] = "nope" });
        await Step("stale", "/config/sources", new() { ["organization"] = "contoso", ["project"] = "tools", ["repositoryType"] = "GitHub" }, revision: "0000000000000000");
        await Step("bad type", "/config/repository-type", new() { ["organization"] = "dnceng", ["project"] = "internal", ["repositoryType"] = "Svn" });

        File.WriteAllText(ConfigPath, before.Replace("\"pollIntervalSeconds\": 120", "\"pollIntervalSeconds\": 60"));
        var edited = ConfigFile();
        await Step("external edit", "/config/sources", new() { ["organization"] = "contoso", ["project"] = "tools", ["repositoryType"] = "GitHub" });
        File.WriteAllText(ConfigPath, "{ not json");
        await Step("unreadable", "/config/sources", new() { ["organization"] = "contoso", ["project"] = "tools", ["repositoryType"] = "GitHub" });

        Assert.Equal(WebShellTests.Expected("""
            duplicate source: 409 Source dnceng-public/public already exists. Nothing was saved.
            duplicate repository: 409 DotNet/Roslyn already exists in dnceng-public/public. Nothing was saved.
            missing repository: 409 dotnet/nope is no longer configured for dnceng-public/public. Nothing was saved.
            missing source: 409 Source nope/nope is no longer configured. Nothing was saved.
            stale: 409 The configuration changed (for example in another tab) after this form was loaded. Nothing was saved. Review the current configuration below and submit again.
            bad type: 400 Repository type must be GitHub or TfsGit.
            external edit: 409 config.json was changed outside this server (for example by editing it or by the console dashboard). Nothing was saved, so those edits are not overwritten. Restart tiger serve to load the file, then make the change again.
            unreadable: 409 config.json could not be read: &#x27;n&#x27; is an invalid start of a property name. Expected a &#x27;&quot;&#x27;. Path: $ | LineNumber: 0 | BytePositionInLine: 2. Nothing was saved. Fix the file and restart tiger serve.
            """), string.Join("\n", results));
        Assert.Equal("{ not json", File.ReadAllText(ConfigPath));
        Assert.NotEqual(before, edited);
        Assert.Equal(2, Runtime(app).Config.Sources.Count);
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task StaleForm_ShowsCurrentConfigurationAndKeepsTypedValue()
    {
        await using var app = await StartAsync(SampleConfig());
        var client = WebShellTests.CreateClient(app);
        var stale = await GetFormAsync(client);
        Assert.Equal(HttpStatusCode302, (await SendAsync(client, "/config/sources/delete", new() { ["organization"] = "dnceng", ["project"] = "internal" })).StatusCode);

        var response = await client.SendAsync(Post("/config/repositories", stale, new() { ["organization"] = "dnceng-public", ["project"] = "public", ["repository"] = "dotnet/sdk" }));

        Assert.Equal(Html("""
            409
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
            <li><a href="/">Tiger</a></li><li aria-current="page">Configuration</li></ol></nav>
            <h1>Configuration</h1>
            <section class="state state-error">
            <h2>Configuration notice</h2>
            <p>The configuration changed (for example in another tab) after this form was loaded. Nothing was saved. Review the current configuration below and submit again.</p>
            </section>
            <table class="data-table"><tbody>
            <tr><th scope="row">Config file</th><td class="mono wrap">DATA/config.json</td></tr>
            <tr><th scope="row">Poll interval</th><td>120s</td></tr>
            <tr><th scope="row">Ingestion window</th><td>7 days</td></tr></tbody>
            </table>
            <p class="secondary">Poll interval and ingestion window are read-only here: edit config.json and restart <code>tiger serve</code> to change them. Source changes are saved to config.json immediately, used by the running poller and backfill on their next pass, and request a full-window backfill.</p>
            <h2>Sources</h2>
            <section class="config-source">
            <h3>dnceng-public / public <span class="secondary">(GitHub)</span></h3>
            <ul>
            <li><span class="mono">dotnet/roslyn</span><a href="/config/remove-repository?organization=dnceng-public&amp;project=public&amp;repository=dotnet%2Froslyn&amp;revision=REV">Remove</a></li>
            <li><span class="mono">dotnet/runtime</span><a href="/config/remove-repository?organization=dnceng-public&amp;project=public&amp;repository=dotnet%2Fruntime&amp;revision=REV">Remove</a></li>
            </ul>
            <div class="filter-fields">
            <form method="post" action="/config/repositories">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="dnceng-public" />
            <input type="hidden" name="project" value="public" />
            <label>Repository (e.g. dotnet/roslyn): <input name="repository" required maxlength="256" value="dotnet/sdk" /></label>
            <button type="submit">Add repository</button>
            </form>
            <form method="post" action="/config/repository-type">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="dnceng-public" />
            <input type="hidden" name="project" value="public" />
            <label>Repository type <select name="repositoryType"><option value="GitHub" selected>GitHub</option><option value="TfsGit">TfsGit</option></select></label>
            <button type="submit">Set type</button>
            </form>
            </div>
            <p><a href="/config/delete-source?organization=dnceng-public&amp;project=public&amp;revision=REV">Delete source</a></p>
            </section>
            <h2>Add source</h2>
            <div class="filter-fields">
            <form method="post" action="/config/sources">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <label>Organization <input name="organization" required maxlength="256" placeholder="dnceng-public" /></label>
            <label>Project <input name="project" required maxlength="256" placeholder="public" /></label>
            <label>Repository type <select name="repositoryType"><option value="GitHub" selected>GitHub</option><option value="TfsGit">TfsGit</option></select></label>
            <button type="submit">Add source</button>
            </form>
            </div>
            <p class="secondary">A new source monitors all repositories until you add one.</p>
            </main>
            """), await MainAsync(response));
    }

    private const System.Net.HttpStatusCode HttpStatusCode302 = System.Net.HttpStatusCode.Redirect;

    [Fact]
    public async Task UnchangedRepositoryType_ReportsNothingChanged_WithoutSaveOrBackfill()
    {
        await using var app = await StartAsync(SampleConfig(), saveFile: false);
        var client = WebShellTests.CreateClient(app);

        var response = await SendAsync(client, "/config/repository-type", new() { ["organization"] = "dnceng", ["project"] = "internal", ["repositoryType"] = "tfsgit" });
        var notice = await client.GetAsync(response.Headers.Location!.OriginalString);

        Assert.Equal("302 /config?change=ID", Location(response));
        Assert.Equal("""<section class="notice" role="status"><h2>Configuration change</h2><p>dnceng/internal already uses TfsGit. Nothing was changed.</p></section>""",
            NoticeRegex().Match(await notice.Content.ReadAsStringAsync()).Value);
        Assert.False(File.Exists(ConfigPath));
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task RemovalConfirmations_DescribeConsequences_AndLastRepositoryWarnsAllRepositories()
    {
        var config = SampleConfig();
        config.Sources[0].Repositories.RemoveAt(1);
        await using var app = await StartAsync(config);
        var client = WebShellTests.CreateClient(app);
        var revision = ConfigurationOperations.Revision(config);

        var lastRepository = await client.GetAsync(ConfigurationWeb.RemoveRepositoryPath(config.Sources[0], "DOTNET/ROSLYN", revision));
        var deleteSource = await client.GetAsync(ConfigurationWeb.DeleteSourcePath(config.Sources[1], revision));
        var stale = await client.GetAsync(ConfigurationWeb.DeleteSourcePath(config.Sources[1], "0000000000000000"));
        var missing = await client.GetAsync(ConfigurationWeb.RemoveRepositoryPath(config.Sources[0], "dotnet/nope", revision));

        Assert.Equal(Html("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
            <li><a href="/">Tiger</a></li>
            <li><a href="/config">Configuration</a></li><li aria-current="page">Remove repository</li></ol></nav>
            <h1>Remove repository</h1>
            <h2>Remove dotnet/roslyn from dnceng-public/public?</h2>
            <p><strong>This is the last repository, so dnceng-public/public will monitor all repositories afterward.</strong> Polling and backfill will then include builds from every repository in the project.</p>
            <p>Confirming saves config.json immediately, applies to the running services on their next pass and requests a full-window backfill. Canceling changes nothing.</p>
            <form method="post" action="/config/repositories/remove">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="dnceng-public" />
            <input type="hidden" name="project" value="public" />
            <input type="hidden" name="repository" value="dotnet/roslyn" />
            <button type="submit">Remove repository</button><a href="/config">Cancel</a>
            </form>
            </main>
            """), await MainAsync(lastRepository));
        Assert.Equal(Html("""
            200
            <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
            <li><a href="/">Tiger</a></li>
            <li><a href="/config">Configuration</a></li><li aria-current="page">Delete source</li></ol></nav>
            <h1>Delete source</h1>
            <h2>Delete source dnceng/internal?</h2>
            <p>Tiger stops polling and backfilling builds from dnceng/internal, including its builds from all repositories. Builds, tests and analyses already cached for it are kept until retention removes them.</p>
            <p>Confirming saves config.json immediately, applies to the running services on their next pass and requests a full-window backfill. Canceling changes nothing.</p>
            <form method="post" action="/config/sources/delete">
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            <input type="hidden" name="organization" value="dnceng" />
            <input type="hidden" name="project" value="internal" />
            <button type="submit">Delete source</button><a href="/config">Cancel</a>
            </form>
            </main>
            """), await MainAsync(deleteSource));
        Assert.Equal(WebShellTests.Expected("""
            409 The configuration changed (for example in another tab) after that link was shown. Nothing was removed. Review the current configuration below and try again.
            404 That source or repository is not configured. Nothing was removed.
            """), $"{(int)stale.StatusCode} {ErrorRegex().Match(await MainAsync(stale)).Groups["error"].Value}\n{(int)missing.StatusCode} {ErrorRegex().Match(await MainAsync(missing)).Groups["error"].Value}");
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task ConfirmingLastRepositoryRemoval_MonitorsAllRepositories()
    {
        var config = SampleConfig();
        config.Sources[0].Repositories.RemoveAt(1);
        await using var app = await StartAsync(config);
        var client = WebShellTests.CreateClient(app);
        var confirmation = await GetFormAsync(client, ConfigurationWeb.RemoveRepositoryPath(config.Sources[0], "dotnet/roslyn", ConfigurationOperations.Revision(config)));

        var response = await client.SendAsync(Post("/config/repositories/remove", confirmation,
            new() { ["organization"] = "dnceng-public", ["project"] = "public", ["repository"] = "dotnet/roslyn" }));
        var notice = await client.GetAsync(response.Headers.Location!.OriginalString);

        Assert.Equal("302 /config?change=ID", Location(response));
        Assert.Equal("""<section class="notice" role="status"><h2>Configuration change</h2><p>Removed dotnet/roslyn from dnceng-public/public; it now monitors all repositories. Saved to config.json and requested a full-window backfill; the running poller and backfill use the change on their next pass.</p></section>""",
            NoticeRegex().Match(await notice.Content.ReadAsStringAsync()).Value);
        Assert.Equal("[]", System.Text.Json.JsonSerializer.Serialize(Runtime(app).Config.Sources[0].Repositories));
        Assert.Equal(2, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task UnknownConfigurationDeepLink_IsNotFound()
    {
        await using var app = await StartAsync(SampleConfig());

        var response = await WebShellTests.CreateClient(app).GetAsync("/config/dnceng/public");

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("AddSource", "", "p", "GitHub", null, "Organization is required.")]
    [InlineData("AddSource", "o", "", "GitHub", null, "Project is required.")]
    [InlineData("AddSource", "o\u0001", "p", "GitHub", null, "Organization must be 256 characters or fewer and cannot contain control characters, '/' or '\\'.")]
    [InlineData("AddSource", "o", "p\\q", "GitHub", null, "Project must be 256 characters or fewer and cannot contain control characters, '/' or '\\'.")]
    [InlineData("AddSource", "o", "p", "Svn", null, "Repository type must be GitHub or TfsGit.")]
    [InlineData("AddSource", "o", "p", "tfsgit", null, null)]
    [InlineData("AddRepository", "o", "p", "", "GitHub", "Repository is required.")]
    [InlineData("AddRepository", "o", "p", "roslyn", "GitHub", "GitHub repositories must be owner/name, for example dotnet/roslyn.")]
    [InlineData("AddRepository", "o", "p", "dotnet/roslyn", "GitHub", null)]
    [InlineData("AddRepository", "o", "p", "roslyn", "TfsGit", null)]
    [InlineData("AddRepository", "o", "p", "6f1c0a52-1d47-4e0c-9b8a-6a8b7d6e7c8f", "TfsGit", null)]
    [InlineData("AddRepository", "o", "p", "a\tb", "TfsGit", "Repository must be 256 characters or fewer and cannot contain control characters.")]
    [InlineData("SetRepositoryType", "o", "p", "", null, "Repository type must be GitHub or TfsGit.")]
    public void Validate_EnforcesStrictInput(string kind, string organization, string project, string value, string? sourceType, string? expected)
    {
        var change = new ConfigChange(Enum.Parse<ConfigChangeKind>(kind), organization, project, value);

        Assert.Equal(expected, ConfigurationOperations.Validate(change, sourceType));
    }

    [Fact]
    public void Validate_RejectsOverlongNames()
    {
        Assert.Equal("Organization must be 256 characters or fewer and cannot contain control characters, '/' or '\\'.",
            ConfigurationOperations.Validate(ConfigChange.AddSource(new string('o', 257), "p", "GitHub")));
    }

    [Fact]
    public void Apply_IsCopyOnWrite_AndRemovesExactCaseVariantFirst()
    {
        var sources = new List<AzdoSource> { new() { Organization = "o", Project = "p", Repositories = ["Repo", "repo"] } };

        var outcome = ConfigEditing.Apply(sources, ConfigChange.RemoveRepository("O", "P", "repo"), out var updated);

        Assert.Equal(ConfigChangeOutcome.Applied, outcome);
        Assert.Equal("""["Repo","repo"]""", System.Text.Json.JsonSerializer.Serialize(sources[0].Repositories));
        Assert.Equal("""["Repo"]""", System.Text.Json.JsonSerializer.Serialize(updated[0].Repositories));
    }

    [GeneratedRegex(@"(?<=>)\s+(?=<)")]
    private static partial Regex BetweenTagsRegex();
    [GeneratedRegex("(?<=name=\"__RequestVerificationToken\" )value=\"[^\"]+\"")]
    private static partial Regex TokenRegex();
    [GeneratedRegex("(?<prefix>name=\"revision\" value=\"|revision=)[0-9a-f]{16}")]
    private static partial Regex RevisionRegex();
    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"(?<value>[^\"]+)\"")]
    private static partial Regex HiddenTokenRegex();
    [GeneratedRegex("name=\"revision\" value=\"(?<value>[0-9a-f]{16})\"")]
    private static partial Regex HiddenRevisionRegex();
    [GeneratedRegex("(?<=change=)[0-9a-f]{12}")]
    private static partial Regex NoticeIdRegex();
    [GeneratedRegex("<section class=\"notice\" role=\"status\">.*?</section>", RegexOptions.Singleline)]
    private static partial Regex NoticeRegex();
    [GeneratedRegex("<h2>Configuration notice</h2>\\s*<p>(?<error>.*?)</p>", RegexOptions.Singleline)]
    private static partial Regex ErrorRegex();
}
