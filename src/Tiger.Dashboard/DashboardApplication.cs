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

internal sealed class DashboardCommand : AsyncCommand<DashboardCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--port <PORT>")]
        [Description("Listen on 127.0.0.1 (no port fallback)")]
        [DefaultValue(ServeHost.DefaultPort)]
        public int Port { get; init; } = ServeHost.DefaultPort;

        public override ValidationResult Validate() =>
            Port is < 1 or > 65535
                ? ValidationResult.Error("--port must be between 1 and 65535.")
                : ValidationResult.Success();
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken ct)
    {
        var directory = TigerEnvironment.GetConfigDirectory();
        return ServeHost.RunAsync(AnsiConsole.Console, directory, settings.Port, _ => TigerRuntime.Create(), ct);
    }
}

internal sealed class ResetCommand : Command
{
    public override int Execute(CommandContext context, CancellationToken ct) =>
        Reset(AnsiConsole.Console, TigerEnvironment.GetConfigDirectory());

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
