namespace Tiger.Dashboard;

public enum ConfigChangeKind
{
    AddSource,
    DeleteSource,
    AddRepository,
    RemoveRepository,
    SetRepositoryType,
    UpdateSource,
    UpdateRepository,
}

/// <summary>
/// One edit of the configured sources. Sources are identified by organization/project
/// (case-insensitive). <see cref="Value"/> is the repository for repository edits and the
/// repository type for source edits. Updates identify the original entry with
/// Organization/Project/OriginalRepository and replace it with NewOrganization/NewProject/Value.
/// </summary>
public sealed record ConfigChange(ConfigChangeKind Kind, string Organization, string Project, string? Value = null,
    string? NewOrganization = null, string? NewProject = null, string? OriginalRepository = null)
{
    public static ConfigChange AddSource(string organization, string project, string? repositoryType = null) =>
        new(ConfigChangeKind.AddSource, organization, project, repositoryType);

    public static ConfigChange DeleteSource(string organization, string project) =>
        new(ConfigChangeKind.DeleteSource, organization, project);

    public static ConfigChange AddRepository(string organization, string project, string repository) =>
        new(ConfigChangeKind.AddRepository, organization, project, repository);

    public static ConfigChange RemoveRepository(string organization, string project, string repository) =>
        new(ConfigChangeKind.RemoveRepository, organization, project, repository);

    public static ConfigChange SetRepositoryType(string organization, string project, string repositoryType) =>
        new(ConfigChangeKind.SetRepositoryType, organization, project, repositoryType);

    public static ConfigChange UpdateSource(string organization, string project, string newOrganization, string newProject, string repositoryType) =>
        new(ConfigChangeKind.UpdateSource, organization, project, repositoryType, newOrganization, newProject);

    public static ConfigChange UpdateRepository(string organization, string project, string repository,
        string newOrganization, string newProject, string newRepository) =>
        new(ConfigChangeKind.UpdateRepository, organization, project, newRepository, newOrganization, newProject, repository);
}

public enum ConfigChangeOutcome
{
    Applied,

    /// <summary>
    /// The submitted values already match the configured entry.
    /// </summary>
    Unchanged,
    DuplicateSource,
    SourceNotFound,
    DuplicateRepository,
    RepositoryNotFound,
}

/// <summary>
/// Source/repository editing rules for the configuration page.
/// Edits are copy-on-write: the current list and its sources are never
/// mutated, so background services enumerating the live list are unaffected until the caller
/// publishes the returned list.
/// </summary>
public static class ConfigEditing
{
    public static string RepositoryPrompt(string repositoryType) =>
        repositoryType.Equals(AzdoRepositoryTypes.TfsGit, StringComparison.OrdinalIgnoreCase)
            ? "Repository name or ID:"
            : "Repository (e.g. dotnet/roslyn):";

    public static AzdoSource? FindSource(IEnumerable<AzdoSource> sources, string organization, string project) =>
        sources.FirstOrDefault(s =>
            s.Organization.Equals(organization, StringComparison.OrdinalIgnoreCase) &&
            s.Project.Equals(project, StringComparison.OrdinalIgnoreCase));

    public static bool HasRepository(AzdoSource source, string repository) =>
        source.Repositories.Contains(repository, StringComparer.OrdinalIgnoreCase);

    public static List<AzdoSource> Clone(IEnumerable<AzdoSource> sources) =>
        [.. sources.Select(s => new AzdoSource
        {
            Organization = s.Organization,
            Project = s.Project,
            RepositoryType = s.RepositoryType,
            Repositories = [.. s.Repositories],
        })];

    /// <summary>
    /// Applies <paramref name="change"/> to a copy of <paramref name="sources"/>. On
    /// <see cref="ConfigChangeOutcome.Applied"/> or <see cref="ConfigChangeOutcome.Unchanged"/>
    /// <paramref name="updated"/> holds the new list; otherwise it is a copy of the input.
    /// Repository types are normalized; an unsupported type throws.
    /// </summary>
    public static ConfigChangeOutcome Apply(IReadOnlyList<AzdoSource> sources, ConfigChange change, out List<AzdoSource> updated)
    {
        updated = Clone(sources);
        var source = FindSource(updated, change.Organization, change.Project);
        switch (change.Kind)
        {
            case ConfigChangeKind.UpdateSource:
                if (source is null)
                {
                    return ConfigChangeOutcome.SourceNotFound;
                }

                var existing = FindSource(updated, change.NewOrganization!, change.NewProject!);
                if (existing is not null && existing != source)
                {
                    return ConfigChangeOutcome.DuplicateSource;
                }

                var newType = AzdoRepositoryTypes.Normalize(change.Value);
                if (source.Organization == change.NewOrganization && source.Project == change.NewProject && source.RepositoryType == newType)
                {
                    return ConfigChangeOutcome.Unchanged;
                }

                source.Organization = change.NewOrganization!;
                source.Project = change.NewProject!;
                source.RepositoryType = newType;
                return ConfigChangeOutcome.Applied;

            case ConfigChangeKind.UpdateRepository:
                if (source is null)
                {
                    return ConfigChangeOutcome.SourceNotFound;
                }

                var destination = FindSource(updated, change.NewOrganization!, change.NewProject!);
                if (destination is null)
                {
                    return ConfigChangeOutcome.SourceNotFound;
                }

                var originalIndex = source.Repositories.IndexOf(change.OriginalRepository!);
                if (originalIndex < 0)
                {
                    originalIndex = source.Repositories.FindIndex(r => r.Equals(change.OriginalRepository, StringComparison.OrdinalIgnoreCase));
                }

                if (originalIndex < 0)
                {
                    return ConfigChangeOutcome.RepositoryNotFound;
                }

                if (destination.Repositories.Where((_, index) => destination != source || index != originalIndex)
                    .Contains(change.Value!, StringComparer.OrdinalIgnoreCase))
                {
                    return ConfigChangeOutcome.DuplicateRepository;
                }

                if (destination == source)
                {
                    if (source.Repositories[originalIndex] == change.Value)
                    {
                        return ConfigChangeOutcome.Unchanged;
                    }

                    source.Repositories[originalIndex] = change.Value!;
                }
                else
                {
                    source.Repositories.RemoveAt(originalIndex);
                    destination.Repositories.Add(change.Value!);
                }

                return ConfigChangeOutcome.Applied;

            case ConfigChangeKind.AddSource:
                if (source is not null)
                {
                    return ConfigChangeOutcome.DuplicateSource;
                }

                updated.Add(new AzdoSource
                {
                    Organization = change.Organization,
                    Project = change.Project,
                    RepositoryType = AzdoRepositoryTypes.Normalize(change.Value),
                    Repositories = [],
                });
                return ConfigChangeOutcome.Applied;

            case ConfigChangeKind.DeleteSource:
                if (source is null)
                {
                    return ConfigChangeOutcome.SourceNotFound;
                }

                updated.Remove(source);
                return ConfigChangeOutcome.Applied;

            case ConfigChangeKind.AddRepository:
                if (source is null)
                {
                    return ConfigChangeOutcome.SourceNotFound;
                }

                if (HasRepository(source, change.Value!))
                {
                    return ConfigChangeOutcome.DuplicateRepository;
                }

                source.Repositories.Add(change.Value!);
                return ConfigChangeOutcome.Applied;

            case ConfigChangeKind.RemoveRepository:
                if (source is null)
                {
                    return ConfigChangeOutcome.SourceNotFound;
                }

                // Prefer the exact entry so a hand-edited list with case variants removes the one chosen.
                var index = source.Repositories.IndexOf(change.Value!);
                if (index < 0)
                {
                    index = source.Repositories.FindIndex(r => r.Equals(change.Value, StringComparison.OrdinalIgnoreCase));
                }

                if (index < 0)
                {
                    return ConfigChangeOutcome.RepositoryNotFound;
                }

                source.Repositories.RemoveAt(index);
                return ConfigChangeOutcome.Applied;

            case ConfigChangeKind.SetRepositoryType:
                if (source is null)
                {
                    return ConfigChangeOutcome.SourceNotFound;
                }

                var type = AzdoRepositoryTypes.Normalize(change.Value);
                if (source.RepositoryType == type)
                {
                    return ConfigChangeOutcome.Unchanged;
                }

                source.RepositoryType = type;
                return ConfigChangeOutcome.Applied;

            default:
                throw new ArgumentOutOfRangeException(nameof(change), change.Kind, "Unknown configuration change.");
        }
    }
}
