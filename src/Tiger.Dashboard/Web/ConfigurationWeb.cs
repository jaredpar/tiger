using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Tiger.Dashboard.Web.Components;

namespace Tiger.Dashboard.Web;

public sealed record ConfigDraft(string Form, string Organization, string Project, string Value,
    string? OriginalOrganization = null, string? OriginalProject = null, string? OriginalRepository = null, string? Days = null);

public sealed record ConfigRemoval(AzdoSource Source, string? Repository, string Revision);

internal sealed record DashboardWebContext(string? SessionName);

internal static class ConfigurationWeb
{
    public const string Path = "/config";
    public const string ScriptPath = "/configuration.js";
    public const string SettingsForm = "settings";
    public const string AddSourceForm = "add-source";
    public const string EditSourceForm = "edit-source";
    public const string AddRepositoryForm = "add-repository";
    public const string EditRepositoryForm = "edit-repository";
    public const string RepositoryTypeForm = "repository-type";
    public const string DeleteSourceForm = "delete-source";
    public const string DeleteRepositoryForm = "delete-repository";
    private static readonly string[] ReadMethods = [HttpMethods.Get, HttpMethods.Head];
    private static readonly Lazy<byte[]> Script = new(() => WebShell.LoadResource("Tiger.Dashboard.Web.configuration.js"));

    public static string EditorPath(string editor, AzdoSource? source = null, string? repository = null, string? revision = null) =>
        QueryHelpers.AddQueryString(Path, new Dictionary<string, string?>
        {
            ["editor"] = editor,
            ["organization"] = source?.Organization,
            ["project"] = source?.Project,
            ["repository"] = repository,
            ["revision"] = revision,
        });

    public static string DeleteSourcePath(AzdoSource source, string revision) =>
        RemovalPath("delete-source", source, null, revision);

    public static string RemoveRepositoryPath(AzdoSource source, string repository, string revision) =>
        RemovalPath("remove-repository", source, repository, revision);

    private static string RemovalPath(string route, AzdoSource source, string? repository, string revision) =>
        QueryHelpers.AddQueryString(Path + "/" + route, new Dictionary<string, string?>
        {
            ["organization"] = source.Organization,
            ["project"] = source.Project,
            ["repository"] = repository,
            ["revision"] = revision,
        });

    public static void MapConfiguration(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods(ScriptPath, ReadMethods, () => Results.Bytes(Script.Value, "text/javascript; charset=utf-8"));
        endpoints.MapMethods(Path, ReadMethods, (HttpContext context, TigerRuntimeHostedService host, ConfigurationOperations operations, IAntiforgery antiforgery) =>
        {
            var runtime = host.Runtime;
            var editor = context.Request.Query["editor"].ToString();
            if (runtime is null || editor.Length == 0)
            {
                return Show(context, antiforgery, runtime, notice: operations.FindNotice(context.Request.Query["change"]));
            }

            var config = runtime.Config;
            ConfigDraft draft;
            switch (editor)
            {
                case SettingsForm:
                    draft = new(editor, "", "", config.PollIntervalSeconds.ToString(CultureInfo.InvariantCulture),
                        Days: config.BackfillDays.ToString(CultureInfo.InvariantCulture));
                    break;
                case AddSourceForm:
                    draft = new(editor, "", "", AzdoRepositoryTypes.GitHub);
                    break;
                case AddRepositoryForm:
                    draft = new(editor, config.Sources.FirstOrDefault()?.Organization ?? "", config.Sources.FirstOrDefault()?.Project ?? "", "");
                    break;
                case EditSourceForm:
                case EditRepositoryForm:
                    var query = context.Request.Query;
                    if (CheckTarget(runtime, query["organization"].ToString(), query["project"].ToString(),
                        editor == EditRepositoryForm ? query["repository"].ToString() : null, query["revision"],
                        out var source, out var repository) is { } failure)
                    {
                        return Show(context, antiforgery, runtime, status: failure.Status, error: failure.Error);
                    }

                    draft = new(editor, source!.Organization, source.Project, repository ?? source.RepositoryType,
                        source.Organization, source.Project, repository);
                    break;
                default:
                    return Show(context, antiforgery, runtime, status: StatusCodes.Status404NotFound, error: "That configuration editor does not exist.");
            }

            return Show(context, antiforgery, runtime, draft: draft);
        });

        foreach (var removal in new[] { "delete-source", "remove-repository" })
        {
            var repositoryRemoval = removal == "remove-repository";
            endpoints.MapMethods($"{Path}/{removal}", ReadMethods, (HttpContext context, TigerRuntimeHostedService host, IAntiforgery antiforgery) =>
            {
                if (host.Runtime is not { } runtime)
                {
                    return Show(context, antiforgery, null);
                }

                var query = context.Request.Query;
                if (CheckTarget(runtime, query["organization"].ToString(), query["project"].ToString(),
                    repositoryRemoval ? query["repository"].ToString() : null, query["revision"],
                    out var source, out var repository) is { } failure)
                {
                    return Show(context, antiforgery, runtime, status: failure.Status, error: failure.Error);
                }

                return Show(context, antiforgery, runtime, removal: new(source!, repository, ConfigurationOperations.Revision(runtime.Config)));
            });
        }

        MapChange(endpoints, "/sources", AddSourceForm, form => ConfigChange.AddSource(form.Organization, form.Project, form.Value));
        MapChange(endpoints, "/sources/edit", EditSourceForm, form => ConfigChange.UpdateSource(
            form.OriginalOrganization!, form.OriginalProject!, form.Organization, form.Project, form.Value));
        MapChange(endpoints, "/sources/delete", DeleteSourceForm, form => ConfigChange.DeleteSource(form.Organization, form.Project));
        MapChange(endpoints, "/repositories", AddRepositoryForm, form => ConfigChange.AddRepository(form.Organization, form.Project, form.Value));
        MapChange(endpoints, "/repositories/edit", EditRepositoryForm, form => ConfigChange.UpdateRepository(
            form.OriginalOrganization!, form.OriginalProject!, form.OriginalRepository!, form.Organization, form.Project, form.Value));
        MapChange(endpoints, "/repositories/remove", DeleteRepositoryForm, form => ConfigChange.RemoveRepository(form.Organization, form.Project, form.Value));
        MapChange(endpoints, "/repository-type", RepositoryTypeForm, form => ConfigChange.SetRepositoryType(form.Organization, form.Project, form.Value));
        MapChange(endpoints, "/settings", SettingsForm, null);

        endpoints.MapMethods(Path + "/{**rest}", ReadMethods, (HttpContext context) => WebShell.NotFound(context.Request.Path.Value ?? Path));
    }

    private static void MapChange(IEndpointRouteBuilder endpoints, string route, string draftForm, Func<ConfigDraft, ConfigChange>? create)
    {
        endpoints.MapPost(Path + route, async (HttpContext context, TigerRuntimeHostedService host, ConfigurationOperations operations, IAntiforgery antiforgery) =>
        {
            if (host.Runtime is not { } runtime)
            {
                return Show(context, antiforgery, null);
            }

            var form = await context.Request.ReadFormAsync();
            var value = draftForm switch
            {
                AddSourceForm or EditSourceForm or RepositoryTypeForm => form["repositoryType"].ToString(),
                SettingsForm => form["pollIntervalSeconds"].ToString(),
                _ => form["repository"].ToString(),
            };
            var organization = form["organization"].ToString().Trim();
            var project = form["project"].ToString().Trim();
            if (draftForm is AddRepositoryForm or EditRepositoryForm && form.TryGetValue("pipeline", out var pipeline))
            {
                var parts = pipeline.ToString().Split('/', 2);
                organization = parts[0];
                project = parts.Length == 2 ? parts[1] : "";
            }

            var draft = new ConfigDraft(draftForm, organization, project, value.Trim(),
                form["originalOrganization"].ToString(), form["originalProject"].ToString(),
                form["originalRepository"].ToString(), form["backfillDays"].ToString().Trim());
            var result = create is null
                ? operations.ApplySettings(runtime, form["revision"], draft.Value, draft.Days!)
                : operations.Apply(runtime, form["revision"], create(draft));
            return result.NoticeId is not null
                ? Results.Redirect(Path + "?change=" + result.NoticeId)
                : Show(context, antiforgery, runtime, error: result.Error, status: result.Status, draft: draft);
        });
    }

    private static ConfigurationResult? CheckTarget(TigerRuntime runtime, string organization, string project, string? repository,
        string? revision, out AzdoSource? source, out string? storedRepository)
    {
        source = ConfigEditing.FindSource(runtime.Config.Sources, organization, project);
        storedRepository = source?.Repositories.FirstOrDefault(r => r.Equals(repository, StringComparison.OrdinalIgnoreCase));
        if (revision != ConfigurationOperations.Revision(runtime.Config))
        {
            return new(StatusCodes.Status409Conflict, "The configuration changed after that link was shown. Nothing was changed. Review the current configuration and try again.");
        }

        return source is null || (repository is not null && storedRepository is null)
            ? new(StatusCodes.Status404NotFound, "That pipeline or repository is not configured. Nothing was changed.") : null;
    }

    private static IResult Show(HttpContext context, IAntiforgery antiforgery, TigerRuntime? runtime,
        string? notice = null, string? error = null, int status = StatusCodes.Status200OK, ConfigDraft? draft = null, ConfigRemoval? removal = null)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (runtime is null)
        {
            status = StatusCodes.Status503ServiceUnavailable;
            error = "Tiger is still starting its background services. Reload this page in a moment.";
        }

        var config = runtime?.Config;
        var tokens = antiforgery.GetAndStoreTokens(context);
        return new RazorComponentResult<ConfigurationPage>(new Dictionary<string, object?>
        {
            [nameof(ConfigurationPage.ConfigPath)] = runtime is null ? null : TigerConfig.GetConfigPath(runtime.Context.ConfigDirectory),
            [nameof(ConfigurationPage.SessionName)] = context.RequestServices.GetRequiredService<DashboardWebContext>().SessionName,
            [nameof(ConfigurationPage.Config)] = config,
            [nameof(ConfigurationPage.Sources)] = config?.Sources,
            [nameof(ConfigurationPage.Revision)] = config is null ? "" : ConfigurationOperations.Revision(config),
            [nameof(ConfigurationPage.Notice)] = notice,
            [nameof(ConfigurationPage.Error)] = error,
            [nameof(ConfigurationPage.Draft)] = draft,
            [nameof(ConfigurationPage.Removal)] = removal,
            [nameof(ConfigurationPage.TokenField)] = tokens.FormFieldName,
            [nameof(ConfigurationPage.Token)] = tokens.RequestToken,
        }) { StatusCode = status };
    }
}
