using Spectre.Console;
using System.Text.Json;

namespace Tiger;

/// <summary>
/// Shared startup checks run by <c>Program.cs</c> before any command. Interactive
/// commands keep their confirmation prompts; headless <c>tiger serve</c> never reads
/// stdin and never deletes data.
/// </summary>
internal static class StartupChecks
{
    public const string ServeCommandName = "serve";

    /// <summary>
    /// True when the first non-option argument selects the headless serve command.
    /// </summary>
    public static bool IsHeadless(string[] args)
    {
        var command = args.FirstOrDefault(a => !a.StartsWith('-'));
        return string.Equals(command, ServeCommandName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Loads config.json. Returns null to continue startup, otherwise the exit code.
    /// </summary>
    public static int? CheckConfiguration(IAnsiConsole console, string configDir, bool headless)
    {
        try
        {
            TigerUtils.SetConfig(TigerConfig.Load(configDir));
            return null;
        }
        catch (JsonException ex)
        {
            var path = TigerConfig.GetConfigPath(configDir);
            console.MarkupLine($"[red]Error:[/] Invalid JSON in config file [bold]{Markup.Escape(path)}[/].");
            console.WriteLine(ex.Message);

            if (headless)
            {
                console.MarkupLine("Fix the file and start [bold]tiger serve[/] again. The default configuration is not used.");
                return 1;
            }

            if (!console.Confirm("Continue launching Tiger with the default configuration?", defaultValue: false))
            {
                return 1;
            }

            TigerUtils.SetConfig(TigerConfig.CreateDefault());
            return null;
        }
    }

    /// <summary>
    /// Checks for an outdated database schema. Interactive mode prompts to delete and
    /// rebuild; headless mode reports and exits without touching any data.
    /// Returns null to continue startup, otherwise the exit code.
    /// </summary>
    public static int? CheckDatabaseSchema(IAnsiConsole console, string configDir, bool headless)
    {
        var dbPath = Path.Combine(configDir, "tiger.db");

        if (!TigerDatabase.IsOutdated(dbPath))
        {
            return null;
        }

        var existingVersion = TigerDatabase.GetExistingSchemaVersion(dbPath);

        if (headless)
        {
            console.MarkupLine($"[red]Error:[/] Database schema is outdated (v{existingVersion} → v{TigerDatabase.CurrentSchemaVersion}): [bold]{Markup.Escape(dbPath)}[/].");
            console.MarkupLine("tiger serve does not delete data. Run [bold]tiger[/] interactively to rebuild the database, then start [bold]tiger serve[/] again.");
            return 1;
        }

        console.MarkupLine($"[yellow]Warning:[/] Database schema is outdated (v{existingVersion} → v{TigerDatabase.CurrentSchemaVersion}).");
        console.MarkupLine("[yellow]The database must be deleted and rebuilt from scratch.[/]");

        if (!console.Confirm("Delete database and repopulate?", defaultValue: true))
        {
            console.MarkupLine("[dim]Aborted. Exiting.[/]");
            return 0;
        }

        // Delete the DB file (and WAL/SHM files if present)
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var file = dbPath + suffix;
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }

        // Delete health and analysis artifacts — they reference DB data that no longer exists
        foreach (var subDir in new[] { TigerUtils.HealthDirectoryName, TigerUtils.AnalysisLogsDirectoryName })
        {
            var dir = Path.Combine(configDir, subDir);
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        console.MarkupLine("[green]Database and artifacts deleted. They will be recreated on next use.[/]");
        return null;
    }
}
