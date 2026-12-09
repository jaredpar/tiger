using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tiger.Dashboard.Web;
using Xunit;

namespace Tiger.Tests;

public partial class ConfigurationPagesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"tiger-config-web-{Guid.NewGuid():N}");
    private string ConfigPath => TigerConfig.GetConfigPath(_directory);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static TigerConfig SampleConfig() => new()
    {
        PollIntervalSeconds = 120,
        BackfillDays = 7,
        Sources =
        [
            new AzdoSource { Organization = "dnceng-public", Project = "public", Repositories = ["dotnet/roslyn", "dotnet/runtime"] },
            new AzdoSource { Organization = "dnceng", Project = "internal", RepositoryType = AzdoRepositoryTypes.TfsGit },
        ],
    };

    private async Task<WebApplication> StartAsync(TigerConfig config, bool saveFile = true, string? sessionName = null)
    {
        Directory.CreateDirectory(_directory);
        if (saveFile)
        {
            config.Save(_directory);
        }

        var context = new TigerContext(_directory, TigerEnvironment.CreateCredential(), null, config);
        var app = ServeHost.Build(ServeHost.DefaultPort,
            _ => new TigerRuntime(context, lifecycle => lifecycle with { Start = () => { } }),
            web => web.UseTestServer(), sessionName: sessionName);
        await app.StartAsync();
        return app;
    }

    private static TigerRuntime Runtime(WebApplication app) => app.Services.GetRequiredService<TigerRuntimeHostedService>().Runtime!;
    private static string Html(string value) => BetweenTagsRegex().Replace(value.ReplaceLineEndings("\n").Trim(), "");

    private async Task<string> MainAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.NotEqual(-1, body.IndexOf("<main>", StringComparison.Ordinal));
        var main = body[body.IndexOf("<main>", StringComparison.Ordinal)..(body.IndexOf("</main>", StringComparison.Ordinal) + 7)];
        return Html(RevisionRegex().Replace(TokenRegex().Replace(main, "value=\"TOKEN\""), "${prefix}REV").Replace(ConfigPath, "DATA/config.json"));
    }

    private static async Task<(string Body, string Cookie)> GetFormAsync(HttpClient client, string path = "/config")
    {
        var response = await client.GetAsync(path);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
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

    private const string GeneralCard = """
        <section class="config-card" aria-labelledby="general-heading">
        <div class="config-card-header"><div><h2 id="general-heading">General settings</h2><p>Polling frequency and the build data window.</p></div>
        <a class="config-button" id="edit-settings" href="/config?editor=settings" data-config-open>Edit</a></div>
        <dl class="config-settings">
        <div><dt>Poll interval</dt><dd>120 <span>seconds</span></dd><p>Time between polling passes.</p></div>
        <div><dt>Ingestion &amp; retention window</dt><dd>7 <span>days</span></dd><p>Fetch recent builds and retain cached data for this window.</p></div>
        </dl></section>
        """;

    private const string SampleLists = """
        <section class="config-card" aria-labelledby="repositories-heading">
        <div class="config-card-header"><div><h2 id="repositories-heading">Repositories <span class="config-count">2</span></h2><p>Repository filters for your configured pipelines.</p></div>
        <a class="config-button config-primary" id="add-repository" href="/config?editor=add-repository" data-config-open>&#x2B; Add repository</a></div>
        <ul class="config-list">
        <li class="config-row"><div><strong>dotnet/roslyn</strong><p>dnceng-public / public <span aria-hidden="true">&middot;</span> GitHub</p></div>
        <div class="config-actions">
        <a class="config-button" id="edit-repository-0-0" aria-label="Edit dotnet/roslyn in dnceng-public/public" href="/config?editor=edit-repository&amp;organization=dnceng-public&amp;project=public&amp;repository=dotnet%2Froslyn&amp;revision=REV" data-config-open>Edit</a>
        <a class="config-button config-delete" id="delete-repository-0-0" aria-label="Delete dotnet/roslyn from dnceng-public/public" href="/config/remove-repository?organization=dnceng-public&amp;project=public&amp;repository=dotnet%2Froslyn&amp;revision=REV" data-config-open>Delete</a>
        </div></li>
        <li class="config-row"><div><strong>dotnet/runtime</strong><p>dnceng-public / public <span aria-hidden="true">&middot;</span> GitHub</p></div>
        <div class="config-actions">
        <a class="config-button" id="edit-repository-0-1" aria-label="Edit dotnet/runtime in dnceng-public/public" href="/config?editor=edit-repository&amp;organization=dnceng-public&amp;project=public&amp;repository=dotnet%2Fruntime&amp;revision=REV" data-config-open>Edit</a>
        <a class="config-button config-delete" id="delete-repository-0-1" aria-label="Delete dotnet/runtime from dnceng-public/public" href="/config/remove-repository?organization=dnceng-public&amp;project=public&amp;repository=dotnet%2Fruntime&amp;revision=REV" data-config-open>Delete</a>
        </div></li></ul>
        <p class="config-footnote">Filters are scoped to a pipeline source. A pipeline with no filters monitors all repositories.</p>
        </section>
        <section class="config-card" aria-labelledby="pipelines-heading">
        <div class="config-card-header"><div><h2 id="pipelines-heading">Pipelines <span class="config-count">2</span></h2><p>Azure DevOps organization/project sources, not individual pipeline definitions.</p></div>
        <a class="config-button config-primary" id="add-pipeline" href="/config?editor=add-source" data-config-open>&#x2B; Add pipeline</a></div>
        <ul class="config-list">
        <li class="config-row"><div><strong>dnceng-public / public</strong><p>GitHub <span aria-hidden="true">&middot;</span> 2 repository filters</p></div>
        <div class="config-actions">
        <a class="config-button" id="edit-pipeline-0" aria-label="Edit dnceng-public/public" href="/config?editor=edit-source&amp;organization=dnceng-public&amp;project=public&amp;revision=REV" data-config-open>Edit</a>
        <a class="config-button config-delete" id="delete-pipeline-0" aria-label="Delete dnceng-public/public" href="/config/delete-source?organization=dnceng-public&amp;project=public&amp;revision=REV" data-config-open>Delete</a>
        </div></li>
        <li class="config-row"><div><strong>dnceng / internal</strong><p>Azure Repos (TfsGit) <span aria-hidden="true">&middot;</span> All repositories</p></div>
        <div class="config-actions">
        <a class="config-button" id="edit-pipeline-1" aria-label="Edit dnceng/internal" href="/config?editor=edit-source&amp;organization=dnceng&amp;project=internal&amp;revision=REV" data-config-open>Edit</a>
        <a class="config-button config-delete" id="delete-pipeline-1" aria-label="Delete dnceng/internal" href="/config/delete-source?organization=dnceng&amp;project=internal&amp;revision=REV" data-config-open>Delete</a>
        </div></li></ul>
        <p class="config-footnote">Saved changes apply on subsequent service passes. Source and window changes request backfill.</p>
        </section>
        """;

    private const string EmptyLists = """
        <section class="config-card" aria-labelledby="repositories-heading">
        <div class="config-card-header"><div><h2 id="repositories-heading">Repositories <span class="config-count">0</span></h2><p>Repository filters for your configured pipelines.</p></div>
        <button class="config-button config-primary" disabled>+ Add repository</button></div>
        <p class="config-empty">Add a pipeline before adding repository filters. <a href="/config?editor=add-source" data-config-open>Add pipeline</a></p>
        <p class="config-footnote">Filters are scoped to a pipeline source. A pipeline with no filters monitors all repositories.</p>
        </section>
        <section class="config-card" aria-labelledby="pipelines-heading">
        <div class="config-card-header"><div><h2 id="pipelines-heading">Pipelines <span class="config-count">0</span></h2><p>Azure DevOps organization/project sources, not individual pipeline definitions.</p></div>
        <a class="config-button config-primary" id="add-pipeline" href="/config?editor=add-source" data-config-open>&#x2B; Add pipeline</a></div>
        <p class="config-empty">No pipelines configured. Add an Azure DevOps organization/project to start monitoring builds.</p>
        <p class="config-footnote">Saved changes apply on subsequent service passes. Source and window changes request backfill.</p>
        </section>
        """;

    private const string SettingsFields = """
        <label class="config-field">Poll interval (seconds)
        <input name="pollIntervalSeconds" type="number" min="1" max="4294967" step="1" required value="120" aria-describedby="interval-help" /></label>
        <p class="config-help" id="interval-help">An active polling sleep finishes before the new interval is used.</p>
        <label class="config-field">Ingestion &amp; retention window (days)
        <input name="backfillDays" type="number" min="1" max="365000" step="1" required value="7" aria-describedby="window-help" /></label>
        <p class="config-help" id="window-help">Controls both historical ingestion and cached-data retention.</p>
        <p class="config-warning">Reducing this window allows normal retention to delete older cached builds, tests and analyses. Saving does not run cleanup immediately.</p>
        """;

    private const string RepositoryFields = """
        <label class="config-field">Pipeline source
        <select name="pipeline" required aria-describedby="pipeline-help">
        <option value="dnceng-public/public" selected>dnceng-public / public (GitHub)</option>
        <option value="dnceng/internal">dnceng / internal (TfsGit)</option>
        </select></label>
        <p class="config-help" id="pipeline-help">Repository filters apply only to the selected organization/project.</p>
        <label class="config-field">Repository <input name="repository" required maxlength="256" value="dotnet/roslyn" aria-describedby="repository-help" /></label>
        <p class="config-help" id="repository-help">For GitHub use owner/name, for example dotnet/roslyn. For Azure Repos use a repository name or ID.</p>
        """;

    private const string Identity = """
        <input type="hidden" name="originalOrganization" value="dnceng-public" />
        <input type="hidden" name="originalProject" value="public" />
        <input type="hidden" name="originalRepository" value="dotnet/roslyn" />
        """;

    private static string Dialog(string heading = "Edit general settings", string action = "/config/settings",
        string fields = SettingsFields, bool open = false, string? error = null, bool deleting = false)
    {
        var validation = error is null ? "" : $$"""
            <div class="config-validation" role="alert" tabindex="-1"><h3>Could not save changes</h3><p>{{error}}</p></div>
            """;
        return Html($$"""
            <dialog class="config-dialog" id="config-editor" aria-labelledby="config-editor-heading" aria-describedby="config-editor-description"{{(open ? " open" : "")}} data-config-dialog>
            <form method="post" action="{{action}}"><div class="config-dialog-content">
            <h2 id="config-editor-heading">{{heading}}</h2>
            <p id="config-editor-description">{{(deleting ? "Confirm this change before saving." : "Save your changes together, or cancel to leave configuration unchanged.")}}</p>
            {{validation}}
            <input type="hidden" name="__RequestVerificationToken" value="TOKEN" />
            <input type="hidden" name="revision" value="REV" />
            {{fields}}
            </div><div class="config-dialog-actions">
            <a class="config-button" href="/config" data-config-cancel>Cancel</a>
            <button type="submit" class="config-button {{(deleting ? "config-danger" : "config-primary")}}">{{(deleting ? "Delete" : "Save")}}</button>
            </div></form></dialog>
            """);
    }

    private static string Page(string? dialog = null, string lists = SampleLists, string? session = null, string? notice = null, string? error = null) => Html($$"""
        <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol>
        <li><a href="/">Tiger</a></li><li aria-current="page">Configuration</li></ol></nav>
        <h1>Configuration</h1><div class="configuration">
        <div class="config-intro"><p>Manage what Tiger monitors and how long it keeps build data.</p>
        {{(session is null ? "" : $"<span class=\"config-session\">Session: {session}</span>")}}</div>
        {{(notice is null ? "" : $"<section class=\"notice\" role=\"status\"><h2>Configuration change</h2><p>{notice}</p></section>")}}
        {{(error is null ? "" : $"<section class=\"state state-error\"><h2>Configuration notice</h2><p>{error}</p></section>")}}
        <p class="config-path">Config file <span class="mono wrap">DATA/config.json</span></p>
        {{GeneralCard}}
        {{lists}}
        {{dialog ?? Dialog()}}
        </div></main>
        """);

    [Theory]
    [InlineData(null)]
    [InlineData("ui-preview")]
    public async Task Index_ShowsCompleteListLayoutAndStartupSession(string? sessionName)
    {
        await using var app = await StartAsync(SampleConfig(), sessionName: sessionName);
        var response = await WebShellTests.CreateClient(app).GetAsync("/config");

        Assert.Equal("no-store, no-cache", response.Headers.CacheControl?.ToString());
        Assert.Equal(Page(session: sessionName), await MainAsync(response));
    }

    [Fact]
    public async Task Index_WithoutSources_HasExplicitEmptyStates()
    {
        await using var app = await StartAsync(new TigerConfig { PollIntervalSeconds = 120, BackfillDays = 7 });

        Assert.Equal(Page(lists: EmptyLists), await MainAsync(await WebShellTests.CreateClient(app).GetAsync("/config")));
    }

    [Fact]
    public async Task Index_WithoutFilters_ExplainsAllRepositoriesAndKeepsAddAvailable()
    {
        var config = SampleConfig();
        config.Sources[0].Repositories.Clear();
        await using var app = await StartAsync(config);
        var response = await WebShellTests.CreateClient(app).GetAsync("/config");
        var main = await MainAsync(response);

        Assert.Equal(Html("""
            <section class="config-card" aria-labelledby="repositories-heading">
            <div class="config-card-header"><div><h2 id="repositories-heading">Repositories <span class="config-count">0</span></h2><p>Repository filters for your configured pipelines.</p></div>
            <a class="config-button config-primary" id="add-repository" href="/config?editor=add-repository" data-config-open>&#x2B; Add repository</a></div>
            <p class="config-empty">No repository filters. Your pipelines monitor all repositories.</p>
            <p class="config-footnote">Filters are scoped to a pipeline source. A pipeline with no filters monitors all repositories.</p>
            </section>
            """), RepositoriesCardRegex().Match(main).Value);
    }

    [Fact]
    public async Task Editors_RenderCompleteSettingsAndRepositoryDialogs()
    {
        var config = SampleConfig();
        await using var app = await StartAsync(config);
        var client = WebShellTests.CreateClient(app);
        var settings = await client.GetAsync("/config?editor=settings");
        var repository = await client.GetAsync(ConfigurationWeb.EditorPath(ConfigurationWeb.EditRepositoryForm, config.Sources[0], "dotnet/roslyn", ConfigurationOperations.Revision(config)));
        var added = await client.GetAsync("/config?editor=add-repository");

        Assert.Equal(Page(Dialog(open: true)), await MainAsync(settings));
        Assert.Equal(Page(Dialog("Edit repository", "/config/repositories/edit", Identity + RepositoryFields, open: true)), await MainAsync(repository));
        Assert.Equal(Page(Dialog("Add repository", "/config/repositories", RepositoryFields.Replace("value=\"dotnet/roslyn\"", "value=\"\""), open: true)), await MainAsync(added));
    }

    [Fact]
    public async Task PipelineEditor_RetainsEscapedInvalidValues()
    {
        await using var app = await StartAsync(SampleConfig());
        var client = WebShellTests.CreateClient(app);
        var before = ConfigFile();
        var response = await SendAsync(client, "/config/sources", new()
        {
            ["organization"] = "a/b", ["project"] = "p\"<x>", ["repositoryType"] = "TfsGit",
        });

        const string fields = """
            <label class="config-field">Organization <input name="organization" required maxlength="256" value="a/b" placeholder="dnceng-public" /></label>
            <label class="config-field">Project <input name="project" required maxlength="256" value="p&quot;&lt;x&gt;" placeholder="public" /></label>
            <label class="config-field">Repository type <select name="repositoryType"><option value="GitHub">GitHub</option><option value="TfsGit" selected>TfsGit</option></select></label>
            <p class="config-warning">A new pipeline monitors all repositories until you add repository filters.</p>
            """;
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(Page(Dialog("Add pipeline", "/config/sources", fields, open: true,
            error: "Organization must be 256 characters or fewer and cannot contain control characters, &#x27;/&#x27; or &#x27;\\&#x27;.")), await MainAsync(response));
        Assert.Equal(before, ConfigFile());
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task InvalidRepository_KeepsDraftInDialog_AndDoesNotSave()
    {
        await using var app = await StartAsync(SampleConfig());
        var client = WebShellTests.CreateClient(app);
        var before = ConfigFile();
        var response = await SendAsync(client, "/config/repositories", new() { ["pipeline"] = "dnceng-public/public", ["repository"] = " roslyn " });

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(Page(Dialog("Add repository", "/config/repositories", RepositoryFields.Replace("value=\"dotnet/roslyn\"", "value=\"roslyn\""),
            open: true, error: "GitHub repositories must be owner/name, for example dotnet/roslyn.")), await MainAsync(response));
        Assert.Equal(before, ConfigFile());
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task Edits_SaveAndPublishTogether_PreservingInFlightSources()
    {
        await using var app = await StartAsync(SampleConfig());
        var client = WebShellTests.CreateClient(app);
        var runtime = Runtime(app);
        var originalSources = runtime.Config.Sources;
        var results = new List<string>();
        async Task Step(string path, Dictionary<string, string> fields)
        {
            var response = await SendAsync(client, path, fields);
            results.Add($"{path}: {Location(response)}; backfills {runtime.Backfill.QueuedRequests}");
        }

        await Step("/config/sources", new() { ["organization"] = " contoso ", ["project"] = " tools ", ["repositoryType"] = "tfsgit" });
        await Step("/config/repositories", new() { ["pipeline"] = "contoso/tools", ["repository"] = " Tools-Repo " });
        await Step("/config/sources/edit", new()
        {
            ["originalOrganization"] = "contoso", ["originalProject"] = "tools",
            ["organization"] = "contoso", ["project"] = "engineering", ["repositoryType"] = "TfsGit",
        });
        await Step("/config/repositories/edit", new()
        {
            ["originalOrganization"] = "dnceng-public", ["originalProject"] = "public", ["originalRepository"] = "dotnet/runtime",
            ["pipeline"] = "contoso/engineering", ["repository"] = "Runtime",
        });
        await Step("/config/repositories/edit", new()
        {
            ["originalOrganization"] = "dnceng-public", ["originalProject"] = "public", ["originalRepository"] = "dotnet/roslyn",
            ["pipeline"] = "dnceng-public/public", ["repository"] = "dotnet/sdk",
        });
        await Step("/config/sources/delete", new() { ["organization"] = "dnceng", ["project"] = "internal" });
        await Step("/config/settings", new() { ["pollIntervalSeconds"] = "60", ["backfillDays"] = "10" });

        Assert.Equal("""
            /config/sources: 302 /config?change=ID; backfills 2
            /config/repositories: 302 /config?change=ID; backfills 3
            /config/sources/edit: 302 /config?change=ID; backfills 4
            /config/repositories/edit: 302 /config?change=ID; backfills 5
            /config/repositories/edit: 302 /config?change=ID; backfills 6
            /config/sources/delete: 302 /config?change=ID; backfills 7
            /config/settings: 302 /config?change=ID; backfills 8
            """.ReplaceLineEndings("\n"), string.Join("\n", results));
        Assert.Equal("""
            {
              "pollIntervalSeconds": 60,
              "backfillDays": 10,
              "sources": [
                {
                  "organization": "dnceng-public",
                  "project": "public",
                  "repositoryType": "GitHub",
                  "repositories": [
                    "dotnet/sdk"
                  ]
                },
                {
                  "organization": "contoso",
                  "project": "engineering",
                  "repositoryType": "TfsGit",
                  "repositories": [
                    "Tools-Repo",
                    "Runtime"
                  ]
                }
              ]
            }
            """.ReplaceLineEndings("\n"), ConfigFile());
        Assert.Equal(ConfigFile(), JsonSerializer.Serialize(runtime.Config, new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n"));
        Assert.Equal(JsonSerializer.Serialize(SampleConfig().Sources), JsonSerializer.Serialize(originalSources));
    }

    [Theory]
    [InlineData("0", "7", "Poll interval must be a whole number between 1 and 4294967 seconds.")]
    [InlineData("4294968", "7", "Poll interval must be a whole number between 1 and 4294967 seconds.")]
    [InlineData("1.5", "7", "Poll interval must be a whole number between 1 and 4294967 seconds.")]
    [InlineData("60", "0", "Ingestion and retention window must be a whole number between 1 and 365000 days.")]
    [InlineData("60", "365001", "Ingestion and retention window must be a whole number between 1 and 365000 days.")]
    [InlineData("60", "many", "Ingestion and retention window must be a whole number between 1 and 365000 days.")]
    public async Task Settings_RejectInvalidValues_AndRetainBothFields(string interval, string days, string error)
    {
        await using var app = await StartAsync(SampleConfig());
        var client = WebShellTests.CreateClient(app);
        var before = ConfigFile();
        var response = await SendAsync(client, "/config/settings", new() { ["pollIntervalSeconds"] = interval, ["backfillDays"] = days });

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(Page(Dialog(fields: SettingsFields.Replace("value=\"120\"", $"value=\"{interval}\"").Replace("value=\"7\"", $"value=\"{days}\""), open: true, error: error)), await MainAsync(response));
        Assert.Equal(before, ConfigFile());
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task IntervalOnlyAndUnchangedSettings_DoNotRequestBackfill()
    {
        await using var app = await StartAsync(SampleConfig());
        var client = WebShellTests.CreateClient(app);
        var interval = await SendAsync(client, "/config/settings", new() { ["pollIntervalSeconds"] = "60", ["backfillDays"] = "7" });
        var unchanged = await SendAsync(client, "/config/settings", new() { ["pollIntervalSeconds"] = "60", ["backfillDays"] = "7" });
        var response = await client.GetAsync(unchanged.Headers.Location!.OriginalString);

        Assert.Equal("302 /config?change=ID", Location(interval));
        Assert.Equal("302 /config?change=ID", Location(unchanged));
        Assert.Equal(Page(notice: "Nothing was changed.").Replace(">120 <span>", ">60 <span>").Replace("value=\"120\"", "value=\"60\""), await MainAsync(response));
        Assert.Equal(60, Runtime(app).Config.PollIntervalSeconds);
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
    }

    [Theory]
    [InlineData("1", "1")]
    [InlineData("4294967", "365000")]
    public async Task Settings_AcceptsSupportedBoundaries(string interval, string days)
    {
        await using var app = await StartAsync(SampleConfig());
        var client = WebShellTests.CreateClient(app);
        var response = await SendAsync(client, "/config/settings", new() { ["pollIntervalSeconds"] = interval, ["backfillDays"] = days });

        Assert.Equal("302 /config?change=ID", Location(response));
        Assert.Equal($"{interval},{days}", $"{Runtime(app).Config.PollIntervalSeconds},{Runtime(app).Config.BackfillDays}");
        Assert.Equal(ConfigFile(), JsonSerializer.Serialize(Runtime(app).Config, new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n"));
        Assert.Equal(2, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task UnchangedPipelineAndRepositoryEdits_DoNotSaveOrBackfill()
    {
        await using var app = await StartAsync(SampleConfig(), saveFile: false);
        var client = WebShellTests.CreateClient(app);
        var source = await SendAsync(client, "/config/sources/edit", new()
        {
            ["originalOrganization"] = "DNCENG-PUBLIC", ["originalProject"] = "PUBLIC",
            ["organization"] = "dnceng-public", ["project"] = "public", ["repositoryType"] = "github",
        });
        var repository = await SendAsync(client, "/config/repositories/edit", new()
        {
            ["originalOrganization"] = "DNCENG-PUBLIC", ["originalProject"] = "PUBLIC", ["originalRepository"] = "DOTNET/ROSLYN",
            ["pipeline"] = "dnceng-public/public", ["repository"] = "dotnet/roslyn",
        });
        var notice = await client.GetAsync(repository.Headers.Location!.OriginalString);

        Assert.Equal("302 /config?change=ID", Location(source));
        Assert.Equal("302 /config?change=ID", Location(repository));
        Assert.Equal(Page(notice: "Nothing was changed."), await MainAsync(notice));
        Assert.False(File.Exists(ConfigPath));
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task MovingLastFilter_WarnsAndValidatesDestinationBeforeAtomicSave()
    {
        var config = SampleConfig();
        config.Sources[0].Repositories.RemoveAt(1);
        config.Sources[1].Repositories.Add("Tools-Repo");
        await using var app = await StartAsync(config);
        var client = WebShellTests.CreateClient(app);
        var editor = await client.GetAsync(ConfigurationWeb.EditorPath(ConfigurationWeb.EditRepositoryForm, config.Sources[0], "dotnet/roslyn", ConfigurationOperations.Revision(config)));
        var editorHtml = DialogRegex().Match(await editor.Content.ReadAsStringAsync()).Value;
        var fields = Identity + RepositoryFields + """
            <p class="config-warning">Moving the last repository filter to a different pipeline makes the original pipeline monitor all repositories.</p>
            """;
        Assert.Equal(Dialog("Edit repository", "/config/repositories/edit", fields, open: true),
            Html(RevisionRegex().Replace(TokenRegex().Replace(editorHtml, "value=\"TOKEN\""), "${prefix}REV")));

        var before = ConfigFile();
        var move = new Dictionary<string, string>
        {
            ["originalOrganization"] = "dnceng-public", ["originalProject"] = "public", ["originalRepository"] = "dotnet/roslyn",
            ["pipeline"] = "dnceng/internal", ["repository"] = "tools-repo",
        };
        var duplicate = await SendAsync(client, "/config/repositories/edit", move);
        Assert.Equal(System.Net.HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("tools-repo already exists in dnceng/internal. Nothing was saved.",
            ValidationRegex().Match(await duplicate.Content.ReadAsStringAsync()).Groups["error"].Value);
        Assert.Equal(before, ConfigFile());
        move["repository"] = "Roslyn";
        var response = await SendAsync(client, "/config/repositories/edit", move);
        var notice = await client.GetAsync(response.Headers.Location!.OriginalString);

        Assert.Equal("302 /config?change=ID", Location(response));
        Assert.Equal("""[[],["Tools-Repo","Roslyn"]]""", JsonSerializer.Serialize(Runtime(app).Config.Sources.Select(source => source.Repositories)));
        Assert.Equal("""<section class="notice" role="status"><h2>Configuration change</h2><p>Moved dotnet/roslyn from dnceng-public/public to dnceng/internal as Roslyn; dnceng-public/public now monitors all repositories. Saved to config.json; changes apply on subsequent service passes. Full-window backfill requested.</p></section>""", Html(NoticeRegex().Match(await notice.Content.ReadAsStringAsync()).Value));
        Assert.Equal(2, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task ConflictsAndTypeValidation_DoNotPartiallyMutateSources()
    {
        await using var app = await StartAsync(SampleConfig());
        var client = WebShellTests.CreateClient(app);
        var before = ConfigFile();
        var results = new List<string>();
        async Task Step(string path, Dictionary<string, string> fields, string? revision = null)
        {
            var response = await SendAsync(client, path, fields, revision);
            var body = await response.Content.ReadAsStringAsync();
            results.Add($"{(int)response.StatusCode} {System.Net.WebUtility.HtmlDecode(ValidationRegex().Match(body).Groups["error"].Value)}");
        }

        await Step("/config/sources", new() { ["organization"] = "DNCENG-public", ["project"] = "PUBLIC", ["repositoryType"] = "GitHub" });
        await Step("/config/repositories", new() { ["pipeline"] = "dnceng-public/public", ["repository"] = "DotNet/Roslyn" });
        await Step("/config/sources/edit", new()
        {
            ["originalOrganization"] = "dnceng", ["originalProject"] = "internal",
            ["organization"] = "dnceng-public", ["project"] = "public", ["repositoryType"] = "GitHub",
        });
        await Step("/config/repositories/edit", new()
        {
            ["originalOrganization"] = "dnceng-public", ["originalProject"] = "public", ["originalRepository"] = "dotnet/roslyn",
            ["pipeline"] = "dnceng-public/public", ["repository"] = "DOTNET/RUNTIME",
        });
        await Step("/config/repositories/edit", new()
        {
            ["originalOrganization"] = "dnceng-public", ["originalProject"] = "public", ["originalRepository"] = "dotnet/roslyn",
            ["pipeline"] = "missing/project", ["repository"] = "dotnet/runtime",
        });
        await Step("/config/repositories/remove", new() { ["organization"] = "dnceng-public", ["project"] = "public", ["repository"] = "dotnet/nope" });
        await Step("/config/settings", new() { ["pollIntervalSeconds"] = "60", ["backfillDays"] = "5" }, revision: "0000000000000000");
        await Step("/config/repository-type", new() { ["organization"] = "dnceng", ["project"] = "internal", ["repositoryType"] = "Svn" });

        Assert.Equal("""
            409 Pipeline dnceng-public/public already exists. Nothing was saved.
            409 DotNet/Roslyn already exists in dnceng-public/public. Nothing was saved.
            409 Pipeline dnceng-public/public already exists. Nothing was saved.
            409 DOTNET/RUNTIME already exists in dnceng-public/public. Nothing was saved.
            409 The selected pipeline is no longer configured. Nothing was saved.
            409 dotnet/nope is no longer configured for dnceng-public/public. Nothing was saved.
            409 The configuration changed (for example in another tab) after this form was loaded. Nothing was saved. Review the current configuration below and submit again.
            400 Repository type must be GitHub or TfsGit.
            """.ReplaceLineEndings("\n"), string.Join("\n", results));
        Assert.Equal(before, ConfigFile());
        Assert.Equal(before, JsonSerializer.Serialize(Runtime(app).Config, new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n"));
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task ExternalAndUnreadableEdits_AreNeverOverwritten()
    {
        await using var app = await StartAsync(SampleConfig());
        var client = WebShellTests.CreateClient(app);
        var external = ConfigFile().Replace("\"pollIntervalSeconds\": 120", "\"pollIntervalSeconds\": 60");
        File.WriteAllText(ConfigPath, external);
        var changed = await SendAsync(client, "/config/settings", new() { ["pollIntervalSeconds"] = "30", ["backfillDays"] = "7" });

        Assert.Equal(System.Net.HttpStatusCode.Conflict, changed.StatusCode);
        Assert.Equal(Page(Dialog(fields: SettingsFields.Replace("value=\"120\"", "value=\"30\""), open: true,
            error: "config.json was changed outside this server (for example by editing it or by the another process). Nothing was saved, so those edits are not overwritten. Restart dashboard to load the file, then make the change again.")), await MainAsync(changed));
        Assert.Equal(external, ConfigFile());
        File.WriteAllText(ConfigPath, "{ not json");
        var unreadable = await SendAsync(client, "/config/settings", new() { ["pollIntervalSeconds"] = "30", ["backfillDays"] = "7" });

        Assert.Equal(System.Net.HttpStatusCode.Conflict, unreadable.StatusCode);
        Assert.Equal(Page(Dialog(fields: SettingsFields.Replace("value=\"120\"", "value=\"30\""), open: true,
            error: "config.json could not be read: &#x27;n&#x27; is an invalid start of a property name. Expected a &#x27;&quot;&#x27;. Path: $ | LineNumber: 0 | BytePositionInLine: 2. Nothing was saved. Fix the file and restart dashboard.")), await MainAsync(unreadable));
        Assert.Equal("{ not json", ConfigFile());
        Assert.Equal(120, Runtime(app).Config.PollIntervalSeconds);
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task SaveFailure_DoesNotPublishOrRequestBackfill()
    {
        await using var app = await StartAsync(SampleConfig(), saveFile: false);
        Directory.CreateDirectory(ConfigPath);
        var client = WebShellTests.CreateClient(app);
        var response = await SendAsync(client, "/config/settings", new() { ["pollIntervalSeconds"] = "60", ["backfillDays"] = "10" });

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(JsonSerializer.Serialize(SampleConfig()), JsonSerializer.Serialize(Runtime(app).Config));
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
        Assert.True(Directory.Exists(ConfigPath));
        var exception = Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(ConfigPath, ""));
        var error = System.Text.Encodings.Web.HtmlEncoder.Default.Encode($"Could not save config.json: {exception.Message} The running configuration was not changed.");

        Assert.Equal(Page(Dialog(fields: SettingsFields.Replace("value=\"120\"", "value=\"60\"").Replace("value=\"7\"", "value=\"10\""), open: true, error: error)).Replace(ConfigPath, "DATA/config.json"), await MainAsync(response));
    }

    [Fact]
    public async Task StaleForm_RetainsDraftAlongsideCurrentConfiguration()
    {
        await using var app = await StartAsync(SampleConfig());
        var client = WebShellTests.CreateClient(app);
        var stale = await GetFormAsync(client);
        await SendAsync(client, "/config/settings", new() { ["pollIntervalSeconds"] = "60", ["backfillDays"] = "7" });
        var response = await client.SendAsync(Post("/config/repositories", stale, new() { ["pipeline"] = "dnceng-public/public", ["repository"] = "dotnet/sdk" }));

        Assert.Equal(System.Net.HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(Page(Dialog("Add repository", "/config/repositories", RepositoryFields.Replace("value=\"dotnet/roslyn\"", "value=\"dotnet/sdk\""), open: true,
            error: "The configuration changed (for example in another tab) after this form was loaded. Nothing was saved. Review the current configuration below and submit again.")).Replace(">120 <span>", ">60 <span>"), await MainAsync(response));
    }

    [Fact]
    public async Task DeleteConfirmations_KeepListContextAndExplainEffects()
    {
        var config = SampleConfig();
        await using var app = await StartAsync(config);
        var client = WebShellTests.CreateClient(app);
        var revision = ConfigurationOperations.Revision(config);
        var repository = await client.GetAsync(ConfigurationWeb.RemoveRepositoryPath(config.Sources[0], "DOTNET/ROSLYN", revision));
        var pipeline = await client.GetAsync(ConfigurationWeb.DeleteSourcePath(config.Sources[1], revision));
        const string repositoryFields = """
            <input type="hidden" name="organization" value="dnceng-public" />
            <input type="hidden" name="project" value="public" />
            <input type="hidden" name="repository" value="dotnet/roslyn" />
            <p>Remove <strong>dotnet/roslyn</strong> from dnceng-public / public?</p>
            <p>Already cached builds, tests and analyses remain until normal retention removes them. Confirming saves immediately and requests backfill; canceling changes nothing.</p>
            """;
        const string pipelineFields = """
            <input type="hidden" name="organization" value="dnceng" />
            <input type="hidden" name="project" value="internal" />
            <p>Stop monitoring <strong>dnceng / internal</strong> and remove its repository filters?</p>
            <p>Already cached builds, tests and analyses remain until normal retention removes them. Confirming saves immediately and requests backfill; canceling changes nothing.</p>
            """;

        Assert.Equal(Page(Dialog("Delete repository filter?", "/config/repositories/remove", repositoryFields, open: true, deleting: true)), await MainAsync(repository));
        Assert.Equal(Page(Dialog("Delete pipeline?", "/config/sources/delete", pipelineFields, open: true, deleting: true)), await MainAsync(pipeline));
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task LastRepository_ConfirmationWarnsAndRemovalMonitorsAll()
    {
        var config = SampleConfig();
        config.Sources[0].Repositories.RemoveAt(1);
        await using var app = await StartAsync(config);
        var client = WebShellTests.CreateClient(app);
        var confirmation = await GetFormAsync(client, ConfigurationWeb.RemoveRepositoryPath(config.Sources[0], "dotnet/roslyn", ConfigurationOperations.Revision(config)));
        const string fields = """
            <input type="hidden" name="organization" value="dnceng-public" />
            <input type="hidden" name="project" value="public" />
            <input type="hidden" name="repository" value="dotnet/roslyn" />
            <p>Remove <strong>dotnet/roslyn</strong> from dnceng-public / public?</p>
            <p class="config-warning">This is the last repository filter. dnceng-public / public will monitor all repositories afterward.</p>
            <p>Already cached builds, tests and analyses remain until normal retention removes them. Confirming saves immediately and requests backfill; canceling changes nothing.</p>
            """;
        var actualDialog = DialogRegex().Match(confirmation.Body).Value;
        Assert.Equal(Dialog("Delete repository filter?", "/config/repositories/remove", fields, open: true, deleting: true),
            Html(RevisionRegex().Replace(TokenRegex().Replace(actualDialog, "value=\"TOKEN\""), "${prefix}REV")));

        var response = await client.SendAsync(Post("/config/repositories/remove", confirmation,
            new() { ["organization"] = "dnceng-public", ["project"] = "public", ["repository"] = "dotnet/roslyn" }));
        var notice = await client.GetAsync(response.Headers.Location!.OriginalString);

        Assert.Equal("302 /config?change=ID", Location(response));
        Assert.Equal("""<section class="notice" role="status"><h2>Configuration change</h2><p>Removed dotnet/roslyn from dnceng-public/public; it now monitors all repositories. Saved to config.json; changes apply on subsequent service passes. Full-window backfill requested.</p></section>""", Html(NoticeRegex().Match(await notice.Content.ReadAsStringAsync()).Value));
        Assert.Equal("[]", JsonSerializer.Serialize(Runtime(app).Config.Sources[0].Repositories));
        Assert.Equal(2, Runtime(app).Backfill.QueuedRequests);
    }

    [Theory]
    [InlineData("delete-source", "0000000000000000", "dnceng", "internal", "", 409, "The configuration changed after that link was shown. Nothing was changed. Review the current configuration and try again.")]
    [InlineData("remove-repository", null, "dnceng-public", "public", "dotnet/nope", 404, "That pipeline or repository is not configured. Nothing was changed.")]
    [InlineData("edit-source", null, "missing", "project", "", 404, "That pipeline or repository is not configured. Nothing was changed.")]
    public async Task DeepLinks_RejectStaleAndMissingTargets(string editor, string? revision, string org, string project, string repository, int status, string error)
    {
        var config = SampleConfig();
        await using var app = await StartAsync(config);
        var source = new AzdoSource { Organization = org, Project = project };
        var current = revision ?? ConfigurationOperations.Revision(config);
        var path = editor switch
        {
            "delete-source" => ConfigurationWeb.DeleteSourcePath(source, current),
            "remove-repository" => ConfigurationWeb.RemoveRepositoryPath(source, repository, current),
            _ => ConfigurationWeb.EditorPath(editor, source, revision: current),
        };
        var response = await WebShellTests.CreateClient(app).GetAsync(path);

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(Page(error: error), await MainAsync(response));
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
    }

    [Fact]
    public async Task UnknownConfigurationDeepLink_IsNotFound()
    {
        await using var app = await StartAsync(SampleConfig());
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await WebShellTests.CreateClient(app).GetAsync("/config/dnceng/public")).StatusCode);
    }

    [Fact]
    public async Task SourceTypeChange_RejectsIncompatibleExistingFilters()
    {
        var config = SampleConfig();
        config.Sources[1].Repositories.Add("Tools-Repo");
        await using var app = await StartAsync(config);
        var client = WebShellTests.CreateClient(app);
        var before = ConfigFile();
        var response = await SendAsync(client, "/config/sources/edit", new()
        {
            ["originalOrganization"] = "dnceng", ["originalProject"] = "internal",
            ["organization"] = "dnceng", ["project"] = "internal", ["repositoryType"] = "GitHub",
        });

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Existing repository filters must use owner/name before switching to GitHub. Edit or delete those filters first.",
            System.Net.WebUtility.HtmlDecode(ValidationRegex().Match(await response.Content.ReadAsStringAsync()).Groups["error"].Value));
        Assert.Equal(before, ConfigFile());
        Assert.Equal(1, Runtime(app).Backfill.QueuedRequests);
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
        Assert.Equal(expected, ConfigurationOperations.Validate(new ConfigChange(Enum.Parse<ConfigChangeKind>(kind), organization, project, value), sourceType));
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
        Assert.Equal("""["Repo","repo"]""", JsonSerializer.Serialize(sources[0].Repositories));
        Assert.Equal("""["Repo"]""", JsonSerializer.Serialize(updated[0].Repositories));
    }

    [GeneratedRegex(@"(?<=>)\s+(?=<)|\r?\n[ \t]*")]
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
    [GeneratedRegex("<h3>Could not save changes</h3>\\s*<p>(?<error>.*?)</p>", RegexOptions.Singleline)]
    private static partial Regex ValidationRegex();
    [GeneratedRegex("<dialog\\b.*?</dialog>", RegexOptions.Singleline)]
    private static partial Regex DialogRegex();
    [GeneratedRegex("<section class=\"config-card\" aria-labelledby=\"repositories-heading\">.*?</section>", RegexOptions.Singleline)]
    private static partial Regex RepositoriesCardRegex();
}
