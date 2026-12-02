using Azure.Identity;

namespace Tiger.Core;

public static class TigerEnvironment
{
    public const string TigerHomeVariable = "TIGER_HOME";

    public static DefaultAzureCredential CreateCredential() =>
        new(new DefaultAzureCredentialOptions
        {
            TenantId = "72f988bf-86f1-41af-91ab-2d7cd011db47",
        });

    public static string GetConfigDirectory()
    {
        var directory = ResolveConfigDirectory(
            Environment.GetEnvironmentVariable(TigerHomeVariable),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Directory.CreateDirectory(directory);
        return directory;
    }

    internal static string ResolveConfigDirectory(string? tigerHome, string userProfile) =>
        string.IsNullOrWhiteSpace(tigerHome)
            ? Path.Combine(userProfile, ".tiger")
            : Path.GetFullPath(tigerHome.Trim());
}
