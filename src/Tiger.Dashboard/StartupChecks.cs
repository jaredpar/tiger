using Spectre.Console;
using System.Text.Json;

namespace Tiger.Dashboard;

internal static class StartupChecks
{
    public static int? CheckConfiguration(IAnsiConsole console, string configDir)
    {
        try
        {
            TigerUtils.SetConfig(TigerConfig.Load(configDir));
            return null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            var path = TigerConfig.GetConfigPath(configDir);
            console.MarkupLine($"[red]Error:[/] Could not load config file [bold]{Markup.Escape(path)}[/].");
            console.WriteLine(ex.Message);
            console.WriteLine("Fix the file and start dashboard again. The default configuration is not used.");
            return 1;
        }
    }

    public static int? CheckDatabaseSchema(IAnsiConsole console, string configDir, string resetCommand = "dashboard reset")
    {
        var dbPath = Path.Combine(configDir, "tiger.db");
        if (!TigerDatabase.IsOutdated(dbPath))
        {
            return null;
        }

        var existingVersion = TigerDatabase.GetExistingSchemaVersion(dbPath);
        console.MarkupLine($"[red]Error:[/] Database schema is outdated (v{existingVersion} → v{TigerDatabase.CurrentSchemaVersion}): [bold]{Markup.Escape(dbPath)}[/].");
        console.WriteLine($"Back up the database, then run `{resetCommand}` to delete it and its SQLite sidecars. Config, reports and logs are preserved. Start dashboard again to recreate the database.");
        return 1;
    }
}
