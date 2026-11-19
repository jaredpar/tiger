using Azure.Identity;

namespace Tiger;

/// <summary>
/// Configuration and credentials for the tiger tools.
/// </summary>
public sealed class TigerContext
{
    /// <summary>
    /// The directory where tiger configuration and data files are stored.
    /// </summary>
    public string ConfigDirectory { get; }

    /// <summary>
    /// Azure credential for AzDO and other Azure services.
    /// </summary>
    public DefaultAzureCredential AzureCredential { get; }

    /// <summary>
    /// Helix bearer token, if a helix.txt file exists in the config directory.
    /// </summary>
    public string? HelixToken { get; }

    /// <summary>
    /// The loaded tiger configuration.
    /// </summary>
    public TigerConfig Config { get; }

    /// <summary>
    /// Path to the SQLite database file.
    /// </summary>
    public string DatabasePath => Path.Combine(ConfigDirectory, "tiger.db");

    private TigerDatabase? _database;

    /// <summary>
    /// Opens (or returns the already-open) SQLite database.
    /// </summary>
    public TigerDatabase GetDatabase()
    {
        _database ??= TigerDatabase.Open(DatabasePath);
        return _database;
    }

    internal TigerContext(string configDirectory, DefaultAzureCredential azureCredential, string? helixToken, TigerConfig config)
    {
        ConfigDirectory = configDirectory;
        AzureCredential = azureCredential;
        HelixToken = helixToken;
        Config = config;
    }
}

public static class TigerUtils
{
    private const string ConfigDirectoryName = ".tiger";
    private static TigerConfig? s_config;
    public const string HealthDirectoryName = "health";
    public const string AnalysisLogsDirectoryName = "analysis-logs";

    public static DefaultAzureCredential CreateCredential() =>
        new DefaultAzureCredential(new DefaultAzureCredentialOptions()
        {
            TenantId = "72f988bf-86f1-41af-91ab-2d7cd011db47",
        });

    /// <summary>
    /// Creates a <see cref="TigerContext"/> with the configuration directory,
    /// Azure credential, config, and optional Helix token.
    /// </summary>
    public static TigerContext CreateContext()
    {
        var configDir = GetConfigDirectory();
        var credential = CreateCredential();
        var helixToken = ReadHelixToken(configDir);
        return new TigerContext(configDir, credential, helixToken, GetConfig(configDir));
    }

    public static TigerConfig GetConfig(string configDirectory) =>
        s_config ??= TigerConfig.Load(configDirectory);

    public static void SetConfig(TigerConfig config) =>
        s_config = config;

    /// <summary>
    /// Environment variable that overrides the data directory for all commands.
    /// </summary>
    public const string TigerHomeVariable = "TIGER_HOME";

    /// <summary>
    /// Gets the configuration (data) directory, creating it if it doesn't exist.
    /// Located at ~/.tiger unless the TIGER_HOME environment variable is set.
    /// </summary>
    public static string GetConfigDirectory()
    {
        var configDir = ResolveConfigDirectory(
            Environment.GetEnvironmentVariable(TigerHomeVariable),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Directory.CreateDirectory(configDir);
        return configDir;
    }

    /// <summary>
    /// Returns the full path of TIGER_HOME when it is set and non-empty, otherwise
    /// ~/.tiger under <paramref name="userProfile"/>.
    /// </summary>
    internal static string ResolveConfigDirectory(string? tigerHome, string userProfile) =>
        string.IsNullOrWhiteSpace(tigerHome)
            ? Path.Combine(userProfile, ConfigDirectoryName)
            : Path.GetFullPath(tigerHome.Trim());

    private static string? ReadHelixToken(string configDir)
    {
        var helixTokenPath = Path.Combine(configDir, "helix.txt");
        if (!File.Exists(helixTokenPath))
            return null;

        var token = File.ReadAllText(helixTokenPath).Trim();
        return string.IsNullOrEmpty(token) ? null : token;
    }

    /// <summary>
    /// Formats a DateTime as local time in a consistent display format.
    /// </summary>
    public static string FormatLocalTime(DateTime dt)
    {
        var local = dt.Kind == DateTimeKind.Utc ? dt.ToLocalTime() : dt;
        return local.ToString("yyyy-MM-dd h:mm tt");
    }

    /// <summary>
    /// Parses an ISO 8601 time string and formats it as local time.
    /// Returns "-" if the string is null or cannot be parsed.
    /// </summary>
    public static string FormatLocalTime(string? isoTime)
    {
        if (isoTime is null) return "-";
        if (DateTime.TryParse(isoTime, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
            return FormatLocalTime(dt);
        return isoTime;
    }
}
