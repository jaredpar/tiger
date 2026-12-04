using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Tiger.Dashboard;

internal static class DashboardApplication
{
    public static CommandApp<DashboardCommand> Create()
    {
        var app = new CommandApp<DashboardCommand>();
        app.Configure(config =>
        {
            config.SetApplicationName("dashboard");
            config.AddCommand<ResetCommand>("reset")
                .WithDescription("Reset database only; preserve config, reports and logs");
        });
        return app;
    }
}

internal class SessionSettings : CommandSettings
{
    [CommandOption("--session <NAME>")]
    [Description("Create or resume an isolated named dashboard")]
    public string? Session { get; init; }

    public override ValidationResult Validate() =>
        Session is not null && !DashboardSession.IsValidName(Session)
            ? ValidationResult.Error(DashboardSession.NameError)
            : ValidationResult.Success();
}

internal sealed class DashboardCommand : AsyncCommand<DashboardCommand.Settings>
{
    public sealed class Settings : SessionSettings
    {
        [CommandOption("--port <PORT>")]
        [Description("Loopback port (main: 5199; session: remembered or automatic)")]
        public int? Port { get; init; }

        public override ValidationResult Validate() =>
            Port is < 1 or > 65535
                ? ValidationResult.Error("--port must be between 1 and 65535.")
                : base.Validate();
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken ct)
    {
        var directory = TigerEnvironment.GetConfigDirectory();
        var session = settings.Session is null ? null : new DashboardSession(directory, settings.Session);
        var dataDirectory = session?.DirectoryPath ?? directory;
        Environment.SetEnvironmentVariable(TigerEnvironment.TigerHomeVariable, dataDirectory);
        return ServeHost.RunAsync(AnsiConsole.Console, dataDirectory,
            settings.Port ?? (session is null ? ServeHost.DefaultPort : 0),
            _ => TigerRuntime.Create(dataDirectory, registerSkills: session is null), ct, session: session);
    }
}

internal sealed class ResetCommand : Command<SessionSettings>
{
    public override int Execute(CommandContext context, SessionSettings settings, CancellationToken ct)
    {
        var root = TigerEnvironment.GetConfigDirectory();
        var directory = settings.Session is null ? root : new DashboardSession(root, settings.Session).DirectoryPath;
        if (!Directory.Exists(directory))
        {
            AnsiConsole.Console.WriteLine("Database reset. Config, reports and logs preserved. Start dashboard to recreate the database.");
            return 0;
        }
        return Reset(AnsiConsole.Console, directory);
    }

    internal static int Reset(IAnsiConsole console, string directory)
    {
        using var ownership = TigerOwnershipLock.AcquireOrReport(
            console, directory, TigerOwnerInfo.ForCurrentProcess("reset"));
        if (ownership is null)
        {
            return 1;
        }

        try
        {
            foreach (var suffix in new[] { "-wal", "-shm", "" })
            {
                File.Delete(Path.Combine(directory, "tiger.db" + suffix));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            console.WriteLine($"Error: Could not reset database: {ex.Message}");
            return 1;
        }

        console.WriteLine("Database reset. Config, reports and logs preserved. Start dashboard to recreate the database.");
        return 0;
    }
}
