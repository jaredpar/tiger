using Spectre.Console;
using Spectre.Console.Cli;
using System.ComponentModel;

namespace Tiger.Commands;

/// <summary>
/// Runs Tiger headless: starts the shared runtime behind a loopback-only web host.
/// Never reads stdin; Ctrl+C stops the runtime and the host.
/// </summary>
public sealed class ServeCommand : AsyncCommand<ServeCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--port <PORT>")]
        [Description("Port to listen on at 127.0.0.1 (default 5199). Tiger never falls back to another port.")]
        [DefaultValue(ServeHost.DefaultPort)]
        public int Port { get; init; } = ServeHost.DefaultPort;

        public override ValidationResult Validate() =>
            Port is < 1 or > 65535
                ? ValidationResult.Error("--port must be between 1 and 65535.")
                : ValidationResult.Success();
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken ct) =>
        ServeHost.RunAsync(
            AnsiConsole.Console,
            TigerUtils.GetConfigDirectory(),
            settings.Port,
            _ => TigerRuntime.Create(),
            ct);
}
