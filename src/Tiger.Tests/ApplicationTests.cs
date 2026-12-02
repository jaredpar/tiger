using System.Diagnostics;
using Xunit;

namespace Tiger.Tests;

public sealed class ApplicationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"tiger-app-{Guid.NewGuid():N}");

    public ApplicationTests()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "config.json"), "{ invalid");
        File.WriteAllText(Path.Combine(_directory, "tiger.db"), "not a database");
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task Cli_NoArguments_ShowsOnlyLiveCommandsDespiteInvalidDashboardStateAndActiveOwner()
    {
        Assert.True(TigerOwnershipLock.TryAcquire(_directory,
            TigerOwnerInfo.ForCurrentProcess(TigerOwnerInfo.DashboardMode), out var ownership, out _));
        using (ownership)
        {
            var result = await RunAsync(typeof(CliApplication));
            Assert.Equal(0, result.ExitCode);
            Assert.Equal("""
                USAGE:
                tiger [OPTIONS] <COMMAND>

                OPTIONS:
                -h, --help    Prints help information

                COMMANDS:
                azdo     Azure DevOps commands
                helix    Helix commands
                """.ReplaceLineEndings("\n"), Normalize(result.Output));
            Assert.Equal("", result.Error);
            Assert.Equal("not a database", File.ReadAllText(Path.Combine(_directory, "tiger.db")));
            Assert.Equal("{ invalid", File.ReadAllText(Path.Combine(_directory, "config.json")));
        }
    }

    [Fact]
    public async Task Dashboard_Help_ExposesOnlyServerOptionsAndReset_WithoutLoadingLocalState()
    {
        var result = await RunAsync(typeof(DashboardApplication), "--help");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("""
            USAGE:
            dashboard [OPTIONS] [COMMAND]

            OPTIONS:
            DEFAULT
            -h, --help                      Prints help information
            --port <PORT>    5199       Listen on 127.0.0.1 (no port fallback)

            COMMANDS:
            reset    Reset database only; preserve config, reports and logs
            """.ReplaceLineEndings("\n"), Normalize(result.Output));
        Assert.Equal("", result.Error);
        Assert.Equal("not a database", File.ReadAllText(Path.Combine(_directory, "tiger.db")));
    }

    [Theory]
    [InlineData("config")]
    [InlineData("status")]
    [InlineData("poll")]
    [InlineData("db")]
    [InlineData("health")]
    [InlineData("serve")]
    public async Task BothApplications_RejectRemovedManagementCommands(string command)
    {
        foreach (var application in new[] { typeof(CliApplication), typeof(DashboardApplication) })
        {
            var result = await RunAsync(application, command);
            Assert.Equal(OperatingSystem.IsWindows() ? -1 : 255, result.ExitCode);
            Assert.Equal($"""
                Error: Unknown command '{command}'.

                {command}
                {new string('^', command.Length)} No such command
                """.ReplaceLineEndings("\n"), Normalize(result.Output + result.Error));
        }
        Assert.Equal("not a database", File.ReadAllText(Path.Combine(_directory, "tiger.db")));
    }

    [Fact]
    public async Task Dashboard_Reset_BypassesInvalidConfigurationAndDatabase()
    {
        var result = await RunAsync(typeof(DashboardApplication), "reset");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("""
            Database reset. Config, reports and logs preserved. Start dashboard to recreate
            the database.
            """.ReplaceLineEndings("\n"), Normalize(result.Output));
        Assert.Equal("", result.Error);
        Assert.Equal("{ invalid", File.ReadAllText(Path.Combine(_directory, "config.json")));
        Assert.Equal("config.json\ntiger.lock",
            string.Join("\n", Directory.GetFiles(_directory).Select(Path.GetFileName).Order(StringComparer.Ordinal)));
    }

    [Fact]
    public async Task Dashboard_DefaultStartup_RejectsInvalidConfigWithoutResettingDatabase()
    {
        var result = await RunAsync(typeof(DashboardApplication));
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("", result.Error);
        Assert.Equal("{ invalid", File.ReadAllText(Path.Combine(_directory, "config.json")));
        Assert.Equal("not a database", File.ReadAllText(Path.Combine(_directory, "tiger.db")));
        Assert.Equal("config.json\ntiger.db\ntiger.lock",
            string.Join("\n", Directory.GetFiles(_directory).Select(Path.GetFileName).Order(StringComparer.Ordinal)));
    }

    [Fact]
    public async Task Dashboard_InvalidPort_FailsBeforeLoadingConfiguration()
    {
        var result = await RunAsync(typeof(DashboardApplication), "--port", "0");
        Assert.Equal(OperatingSystem.IsWindows() ? -1 : 255, result.ExitCode);
        Assert.Equal("Error: --port must be between 1 and 65535.", Normalize(result.Output + result.Error));
    }

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(Type application, params string[] arguments)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        process.StartInfo.ArgumentList.Add(application.Assembly.Location);
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }
        process.StartInfo.Environment[TigerEnvironment.TigerHomeVariable] = _directory;
        process.StartInfo.Environment["NO_COLOR"] = "1";
        process.StartInfo.Environment["COLUMNS"] = "80";
        process.StartInfo.Environment["TERM"] = "dumb";
        // Spectre enables ANSI decorations (e.g. bold defaults) when it detects a CI host.
        foreach (var variable in new[] { "CI", "GITHUB_ACTIONS", "TF_BUILD", "GITLAB_CI", "TRAVIS", "APPVEYOR", "JENKINS_URL", "TEAMCITY_VERSION", "bamboo_buildNumber", "BITBUCKET_BUILD_NUMBER", "CONTINUOUS_INTEGRATION" })
        {
            process.StartInfo.Environment.Remove(variable);
        }
        process.Start();
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        return (process.ExitCode, await output, await error);
    }

    private static string Normalize(string text) =>
        string.Join("\n", text.ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim())).Trim();
}
