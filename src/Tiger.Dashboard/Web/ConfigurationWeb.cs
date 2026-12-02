using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Tiger.Dashboard.Web.Components;

namespace Tiger.Dashboard.Web;

/// <summary>
/// Values a user typed into a configuration form, kept when the submission is rejected.
/// </summary>
public sealed record ConfigDraft(string Form, string Organization, string Project, string Value);

/// <summary>
/// A removal awaiting confirmation. <see cref="Repository"/> is null for deleting a source.
/// </summary>
public sealed record ConfigRemoval(AzdoSource Source, string? Repository, string Revision);

/// <summary>
/// Configuration area (CFG-1/CFG-2): shows config.json settings and edits sources,
/// repositories and repository types through <see cref="ConfigurationOperations"/>.
/// </summary>
internal static class ConfigurationWeb
{
    public const string Path = "/config";
    public const string AddSourceForm = "add-source";
    public const string AddRepositoryForm = "add-repository";
    public const string RepositoryTypeForm = "repository-type";
    private static readonly string[] ReadMethods = [HttpMethods.Get, HttpMethods.Head];

    public static string DeleteSourcePath(AzdoSource source, string revision) =>
        QueryHelpers.AddQueryString(Path + "/delete-source", new Dictionary<string, string?>
        {
            ["organization"] = source.Organization,
            ["project"] = source.Project,
            ["revision"] = revision,
        });

    public static string RemoveRepositoryPath(AzdoSource source, string repository, string revision) =>
        QueryHelpers.AddQueryString(Path + "/remove-repository", new Dictionary<string, string?>
        {
            ["organization"] = source.Organization,
            ["project"] = source.Project,
            ["repository"] = repository,
            ["revision"] = revision,
        });

    public static void MapConfiguration(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods(Path, ReadMethods, (HttpContext context, TigerRuntimeHostedService host, ConfigurationOperations operations, IAntiforgery antiforgery) =>
            Show(context, antiforgery, host.Runtime, notice: operations.FindNotice(context.Request.Query["change"])));

        foreach (var removal in new[] { "delete-source", "remove-repository" })
        {
            var repositoryRemoval = removal == "remove-repository";
            endpoints.MapMethods($"{Path}/{removal}", ReadMethods, (HttpContext context, TigerRuntimeHostedService host, IAntiforgery antiforgery) =>
            {
                var query = context.Request.Query;
                return Confirm(context, antiforgery, host.Runtime, query["organization"].ToString(), query["project"].ToString(),
                    repositoryRemoval ? query["repository"].ToString() : null, query["revision"]);
            });
        }

        MapChange(endpoints, "/sources", AddSourceForm, form => ConfigChange.AddSource(form.Organization, form.Project, form.Value));
        MapChange(endpoints, "/sources/delete", null, form => ConfigChange.DeleteSource(form.Organization, form.Project));
        MapChange(endpoints, "/repositories", AddRepositoryForm, form => ConfigChange.AddRepository(form.Organization, form.Project, form.Value));
        MapChange(endpoints, "/repositories/remove", null, form => ConfigChange.RemoveRepository(form.Organization, form.Project, form.Value));
        MapChange(endpoints, "/repository-type", RepositoryTypeForm, form => ConfigChange.SetRepositoryType(form.Organization, form.Project, form.Value));

        endpoints.MapMethods(Path + "/{**rest}", ReadMethods, (HttpContext context) => WebShell.NotFound(context.Request.Path.Value ?? Path));
    }

    private static void MapChange(IEndpointRouteBuilder endpoints, string route, string? draftForm, Func<ConfigDraft, ConfigChange> create)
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
                AddSourceForm or RepositoryTypeForm => form["repositoryType"].ToString(),
                _ => form["repository"].ToString(),
            };
            var draft = new ConfigDraft(draftForm ?? "", form["organization"].ToString().Trim(), form["project"].ToString().Trim(), value.Trim());
            var result = operations.Apply(runtime, form["revision"], create(draft));
            return result.NoticeId is not null
                ? Results.Redirect(Path + "?change=" + result.NoticeId)
                : Show(context, antiforgery, runtime, error: result.Error, status: result.Status, draft: draftForm is null ? null : draft);
        });
    }

    private static IResult Confirm(HttpContext context, IAntiforgery antiforgery, TigerRuntime? runtime,
        string organization, string project, string? repository, string? revision)
    {
        if (runtime is null)
        {
            return Show(context, antiforgery, null);
        }

        var current = ConfigurationOperations.Revision(runtime.Config);
        var source = ConfigEditing.FindSource(runtime.Config.Sources, organization, project);
        if (revision != current)
        {
            return Show(context, antiforgery, runtime, status: StatusCodes.Status409Conflict,
                error: "The configuration changed (for example in another tab) after that link was shown. Nothing was removed. Review the current configuration below and try again.");
        }

        if (source is null || (repository is not null && !ConfigEditing.HasRepository(source, repository)))
        {
            return Show(context, antiforgery, runtime, status: StatusCodes.Status404NotFound,
                error: "That source or repository is not configured. Nothing was removed.");
        }

        var stored = repository is null ? null : source.Repositories.First(r => r.Equals(repository, StringComparison.OrdinalIgnoreCase));
        return Show(context, antiforgery, runtime, removal: new ConfigRemoval(source, stored, current));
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
