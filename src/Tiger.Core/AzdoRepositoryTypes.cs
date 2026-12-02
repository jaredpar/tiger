namespace Tiger.Core;

public static class AzdoRepositoryTypes
{
    public const string GitHub = "GitHub";
    public const string TfsGit = "TfsGit";

    public static bool IsGitHub(string? repositoryType) =>
        repositoryType is null || repositoryType.Equals(GitHub, StringComparison.OrdinalIgnoreCase);

    public static bool IsSupported(string? repositoryType) =>
        repositoryType is not null &&
        (repositoryType.Equals(GitHub, StringComparison.OrdinalIgnoreCase) ||
         repositoryType.Equals(TfsGit, StringComparison.OrdinalIgnoreCase));

    public static string Normalize(string? repositoryType)
    {
        if (repositoryType is null || repositoryType.Equals(GitHub, StringComparison.OrdinalIgnoreCase))
        {
            return GitHub;
        }
        if (repositoryType.Equals(TfsGit, StringComparison.OrdinalIgnoreCase))
        {
            return TfsGit;
        }
        throw new InvalidOperationException($"Unsupported AzDO repository type '{repositoryType}'. Supported values are '{GitHub}' and '{TfsGit}'.");
    }
}
