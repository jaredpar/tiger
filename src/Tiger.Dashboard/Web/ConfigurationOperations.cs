using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Tiger.Dashboard.Web;

/// <summary>
/// Result of a web configuration change: an error with its HTTP status, or the id of the
/// success notice shown after the redirect.
/// </summary>
internal sealed record ConfigurationResult(int Status, string? Error = null, string? NoticeId = null);

/// <summary>
/// Coordinates web configuration edits against the running process. Edits are
/// serialized, rejected when the submitting form is stale (whole-config revision) or when
/// config.json was changed outside this server, saved before being published to the shared
/// <see cref="TigerConfig"/>. Source and data-window changes request a full-window backfill.
/// </summary>
internal sealed class ConfigurationOperations
{
    public const int MaxLength = 256;
    public const int MaxPollIntervalSeconds = 4294967;
    public const int MaxBackfillDays = 365000;
    private const int NoticeLimit = 32;
    private readonly Lock _gate = new();
    private readonly ConcurrentDictionary<string, string> _notices = new();
    private readonly ConcurrentQueue<string> _noticeOrder = new();

    /// <summary>
    /// Fingerprint of the whole configuration; forms carry it to detect stale edits.
    /// </summary>
    public static string Revision(TigerConfig config) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(config))))[..16];

    public string? FindNotice(string? id) => id is not null && _notices.TryGetValue(id, out var message) ? message : null;

    /// <summary>
    /// Validates user-entered values for an add or type change. Removals target existing
    /// entries and are not validated beyond existing.
    /// </summary>
    public static string? Validate(ConfigChange change, string? repositoryType = null)
    {
        if (change.Kind is ConfigChangeKind.AddSource or ConfigChangeKind.UpdateSource)
        {
            return ValidateName("Organization", change.NewOrganization ?? change.Organization)
                ?? ValidateName("Project", change.NewProject ?? change.Project)
                ?? ValidateType(change.Value);
        }

        if (change.Kind == ConfigChangeKind.SetRepositoryType)
        {
            return ValidateType(change.Value);
        }

        if (change.Kind is ConfigChangeKind.AddRepository or ConfigChangeKind.UpdateRepository)
        {
            var repository = change.Value ?? "";
            if (repository.Length == 0)
            {
                return "Repository is required.";
            }

            if (repository.Length > MaxLength || repository.Any(char.IsControl))
            {
                return $"Repository must be {MaxLength} characters or fewer and cannot contain control characters.";
            }

            if (AzdoRepositoryTypes.IsGitHub(repositoryType) && !AgentComposerWeb.ValidRepository(repository))
            {
                return "GitHub repositories must be owner/name, for example dotnet/roslyn.";
            }
        }

        return null;
    }

    public ConfigurationResult Apply(TigerRuntime runtime, string? revision, ConfigChange change)
        => ApplyCore(runtime, revision, change, null, null);

    public ConfigurationResult ApplySettings(TigerRuntime runtime, string? revision, string interval, string days)
        => ApplyCore(runtime, revision, null, interval, days);

    private ConfigurationResult ApplyCore(TigerRuntime runtime, string? revision, ConfigChange? change, string? interval, string? days)
    {
        var config = runtime.Config;
        lock (_gate)
        {
            if (revision != Revision(config))
            {
                return new(StatusCodes.Status409Conflict,
                    "The configuration changed (for example in another tab) after this form was loaded. Nothing was saved. Review the current configuration below and submit again.");
            }

            var source = change is null ? null : ConfigEditing.FindSource(config.Sources, change.Organization, change.Project);
            var destination = change?.Kind == ConfigChangeKind.UpdateRepository
                ? ConfigEditing.FindSource(config.Sources, change.NewOrganization!, change.NewProject!) : source;
            if (change is not null && Validate(change, destination?.RepositoryType) is { } invalid)
            {
                return new(StatusCodes.Status400BadRequest, invalid);
            }

            var pollInterval = config.PollIntervalSeconds;
            var backfillDays = config.BackfillDays;
            if (change is null)
            {
                if (!int.TryParse(interval, out pollInterval) || pollInterval is < 1 or > MaxPollIntervalSeconds)
                {
                    return new(StatusCodes.Status400BadRequest, $"Poll interval must be a whole number between 1 and {MaxPollIntervalSeconds} seconds.");
                }

                if (!int.TryParse(days, out backfillDays) || backfillDays is < 1 or > MaxBackfillDays)
                {
                    return new(StatusCodes.Status400BadRequest, $"Ingestion and retention window must be a whole number between 1 and {MaxBackfillDays} days.");
                }
            }

            if (change?.Kind is ConfigChangeKind.UpdateSource or ConfigChangeKind.SetRepositoryType
                && AzdoRepositoryTypes.IsGitHub(change.Value) && source is not null
                && source.Repositories.Any(repository => !AgentComposerWeb.ValidRepository(repository)))
            {
                return new(StatusCodes.Status400BadRequest, "Existing repository filters must use owner/name before switching to GitHub. Edit or delete those filters first.");
            }

            var directory = runtime.Context.ConfigDirectory;
            if (ExternalChange(config, directory) is { } external)
            {
                return new(StatusCodes.Status409Conflict, external);
            }

            var updated = config.Sources;
            var outcome = change is null
                ? pollInterval == config.PollIntervalSeconds && backfillDays == config.BackfillDays ? ConfigChangeOutcome.Unchanged : ConfigChangeOutcome.Applied
                : ConfigEditing.Apply(config.Sources, change, out updated);
            switch (outcome)
            {
                case ConfigChangeOutcome.DuplicateSource:
                    return new(StatusCodes.Status409Conflict, $"Pipeline {change!.NewOrganization ?? source!.Organization}/{change.NewProject ?? source!.Project} already exists. Nothing was saved.");
                case ConfigChangeOutcome.DuplicateRepository:
                    return new(StatusCodes.Status409Conflict, $"{change!.Value} already exists in {destination!.Organization}/{destination.Project}. Nothing was saved.");
                case ConfigChangeOutcome.SourceNotFound:
                    return new(StatusCodes.Status409Conflict, "The selected pipeline is no longer configured. Nothing was saved.");
                case ConfigChangeOutcome.RepositoryNotFound:
                    return new(StatusCodes.Status409Conflict, $"{change!.OriginalRepository ?? change.Value} is no longer configured for {source!.Organization}/{source.Project}. Nothing was saved.");
                case ConfigChangeOutcome.Unchanged:
                    return new(StatusCodes.Status303SeeOther, NoticeId: AddNotice("Nothing was changed."));
            }

            var candidate = new TigerConfig
            {
                PollIntervalSeconds = pollInterval,
                BackfillDays = backfillDays,
                Sources = updated,
            };
            try
            {
                candidate.Save(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                runtime.ServiceLog.Error("Config", $"Could not save config.json: {ex.Message}");
                return new(StatusCodes.Status503ServiceUnavailable, $"Could not save config.json: {ex.Message} The running configuration was not changed.");
            }

            // Background services enumerate config.Sources; publishing a new list (rather than
            // mutating the live one) lets an in-flight pass finish with the old sources.
            config.Sources = updated;
            var requestBackfill = change is not null || config.BackfillDays != backfillDays;
            config.PollIntervalSeconds = pollInterval;
            config.BackfillDays = backfillDays;
            if (requestBackfill)
            {
                runtime.Backfill.RequestBackfill();
            }

            var summary = change is null ? "Updated general settings" : Describe(change, source, updated);
            var effect = requestBackfill ? " Full-window backfill requested." : "";
            runtime.ServiceLog.Info("Config", $"{summary} (web).{effect}");
            return new(StatusCodes.Status303SeeOther, NoticeId: AddNotice(
                $"{summary}. Saved to config.json; changes apply on subsequent service passes.{effect}"));
        }
    }

    private static string Describe(ConfigChange change, AzdoSource? before, List<AzdoSource> updated)
    {
        var name = before is null ? $"{change.Organization}/{change.Project}" : $"{before.Organization}/{before.Project}";
        return change.Kind switch
        {
            ConfigChangeKind.UpdateSource => $"Updated pipeline {name} to {change.NewOrganization}/{change.NewProject}",
            ConfigChangeKind.UpdateRepository when change.Organization.Equals(change.NewOrganization, StringComparison.OrdinalIgnoreCase)
                && change.Project.Equals(change.NewProject, StringComparison.OrdinalIgnoreCase) => $"Updated {change.OriginalRepository} to {change.Value} in {name}",
            ConfigChangeKind.UpdateRepository => $"Moved {change.OriginalRepository} from {name} to {change.NewOrganization}/{change.NewProject} as {change.Value}"
                + (ConfigEditing.FindSource(updated, change.Organization, change.Project)!.Repositories.Count == 0 ? $"; {name} now monitors all repositories" : ""),
            ConfigChangeKind.AddSource => $"Added pipeline {name} ({AzdoRepositoryTypes.Normalize(change.Value)}), monitoring all repositories",
            ConfigChangeKind.DeleteSource => $"Deleted pipeline {name}; its cached builds are kept until retention removes them",
            ConfigChangeKind.AddRepository => $"Added {change.Value} to {name}",
            ConfigChangeKind.RemoveRepository when ConfigEditing.FindSource(updated, change.Organization, change.Project)!.Repositories.Count == 0 =>
                $"Removed {change.Value} from {name}; it now monitors all repositories",
            ConfigChangeKind.RemoveRepository => $"Removed {change.Value} from {name}",
            _ => $"Set repository type for {name} to {AzdoRepositoryTypes.Normalize(change.Value)}",
        };
    }

    /// <summary>
    /// Refuses to overwrite config.json when it no longer matches the configuration this
    /// server runs with. A missing file has nothing to overwrite.
    /// </summary>
    private static string? ExternalChange(TigerConfig config, string directory)
    {
        if (!File.Exists(TigerConfig.GetConfigPath(directory)))
        {
            return null;
        }

        TigerConfig disk;
        try
        {
            disk = TigerConfig.Load(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return $"config.json could not be read: {ex.Message} Nothing was saved. Fix the file and restart dashboard.";
        }

        return Revision(disk) == Revision(config) ? null
            : "config.json was changed outside this server (for example by editing it or by the another process). Nothing was saved, so those edits are not overwritten. Restart dashboard to load the file, then make the change again.";
    }

    private static string? ValidateName(string label, string value)
    {
        if (value.Length == 0)
        {
            return $"{label} is required.";
        }

        return value.Length > MaxLength || value.Any(c => char.IsControl(c) || c is '/' or '\\')
            ? $"{label} must be {MaxLength} characters or fewer and cannot contain control characters, '/' or '\\'."
            : null;
    }

    private static string? ValidateType(string? value) =>
        AzdoRepositoryTypes.IsSupported(value) ? null : $"Repository type must be {AzdoRepositoryTypes.GitHub} or {AzdoRepositoryTypes.TfsGit}.";

    private string AddNotice(string message)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        _notices[id] = message;
        _noticeOrder.Enqueue(id);
        while (_noticeOrder.Count > NoticeLimit && _noticeOrder.TryDequeue(out var old))
        {
            _notices.TryRemove(old, out _);
        }

        return id;
    }
}
