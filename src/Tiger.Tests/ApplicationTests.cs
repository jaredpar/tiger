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
            -h, --help              Prints help information
            --session <NAME>    Create or resume an isolated named dashboard
            --port <PORT>       Loopback port (main: 5199; session: remembered or
            automatic)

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dashboard_InvalidSession_FailsBeforeCreatingAnySession(bool reset)
    {
        var result = await RunAsync(typeof(DashboardApplication),
            reset ? ["reset", "--session", "../main"] : ["--session", "../main"]);
        Assert.Equal(OperatingSystem.IsWindows() ? -1 : 255, result.ExitCode);
        Assert.Equal("""
            Error: --session must start with an ASCII letter or digit and contain only ASCII
            letters, digits, hyphens or underscores (maximum 64 characters).
            """.ReplaceLineEndings("\n"), Normalize(result.Output + result.Error));
        Assert.False(Directory.Exists(Path.Combine(_directory, "sessions")));
    }

    [Fact]
    public async Task Dashboard_SessionReset_IgnoresInvalidMetadataAndPreservesMainFiles()
    {
        var session = new DashboardSession(_directory, "blah");
        Directory.CreateDirectory(session.DirectoryPath);
        File.WriteAllText(Path.Combine(session.DirectoryPath, "config.json"), "{ session config");
        File.WriteAllText(Path.Combine(session.DirectoryPath, "session.json"), "{ invalid metadata");
        File.WriteAllText(Path.Combine(session.DirectoryPath, "tiger.db"), "session database");
        File.WriteAllText(Path.Combine(session.DirectoryPath, "tiger.db-wal"), "session wal");
        File.WriteAllText(Path.Combine(session.DirectoryPath, "tiger.db-shm"), "session shm");

        Assert.True(TigerOwnershipLock.TryAcquire(_directory,
            TigerOwnerInfo.ForCurrentProcess(TigerOwnerInfo.DashboardMode), out var mainOwnership, out _));
        using var activeMain = mainOwnership;
        var result = await RunAsync(typeof(DashboardApplication), "reset", "--session", "BLAH");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("", result.Error);
        Assert.Equal("""
            Database reset. Config, reports and logs preserved. Start dashboard to recreate
            the database.
            """.ReplaceLineEndings("\n"), Normalize(result.Output));
        Assert.Equal("""
            config.json
            session.json
            tiger.lock
            """.ReplaceLineEndings("\n"),
            string.Join("\n", Directory.GetFiles(session.DirectoryPath).Select(Path.GetFileName).Order(StringComparer.Ordinal)));
        Assert.Equal("{ session config", File.ReadAllText(Path.Combine(session.DirectoryPath, "config.json")));
        Assert.Equal("{ invalid metadata", File.ReadAllText(Path.Combine(session.DirectoryPath, "session.json")));
        Assert.Equal("{ invalid", File.ReadAllText(Path.Combine(_directory, "config.json")));
        Assert.Equal("not a database", File.ReadAllText(Path.Combine(_directory, "tiger.db")));
    }

    [Fact]
    public async Task Dashboard_MissingSessionReset_DoesNotInitializeIt()
    {
        var result = await RunAsync(typeof(DashboardApplication), "reset", "--session", "absent");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("", result.Error);
        Assert.Equal("""
            Database reset. Config, reports and logs preserved. Start dashboard to recreate
            the database.
            """.ReplaceLineEndings("\n"), Normalize(result.Output));
        Assert.False(Directory.Exists(Path.Combine(_directory, "sessions")));
        Assert.Equal("not a database", File.ReadAllText(Path.Combine(_directory, "tiger.db")));
    }

    [Fact]
    public async Task Dashboard_SessionHelp_DoesNotInitializeIt()
    {
        var result = await RunAsync(typeof(DashboardApplication), "reset", "--session", "blah", "--help");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("", result.Error);
        Assert.Equal("""
            DESCRIPTION:
            Reset database only; preserve config, reports and logs

            USAGE:
            dashboard reset [OPTIONS]

            OPTIONS:
            -h, --help              Prints help information
            --session <NAME>    Create or resume an isolated named dashboard
            """.ReplaceLineEndings("\n"), Normalize(result.Output));
        Assert.False(Directory.Exists(Path.Combine(_directory, "sessions")));
    }

    [Fact]
    public async Task Dashboard_SessionStartup_ResumesSelectedDirectoryAndUrlDespiteInvalidMainDatabase()
    {
        File.WriteAllText(Path.Combine(_directory, "config.json"), """{"sources":[]}""");
        var session = new DashboardSession(_directory, "smoke");
        string? originalUrl = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var client = new HttpClient();
            using var process = CreateProcess(typeof(DashboardApplication), "--session", "SMOKE");
            process.StartInfo.Environment["COLUMNS"] = "500";
            process.Start();
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            string? url = null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                while (url is null)
                {
                    if (process.HasExited)
                    {
                        throw new InvalidOperationException($"Dashboard exited: {await output}\n{await error}");
                    }
                    var owner = TigerOwnershipLock.ReadOwner(session.DirectoryPath);
                    if (owner?.Url is { } address && owner.Pid == process.Id)
                    {
                        try
                        {
                            if (await client.GetStringAsync(address + "/ready", timeout.Token) == "ready\n")
                            {
                                url = address;
                            }
                        }
                        catch (HttpRequestException)
                        {
                            // Retry a transient connection failure while this process becomes ready.
                        }
                    }
                    await Task.Delay(20, timeout.Token);
                }
                Assert.Equal(originalUrl ?? url, url);
                originalUrl = url;
                Assert.True(File.Exists(Path.Combine(session.DirectoryPath, "tiger.db")));
                Assert.Equal("""{"sources":[]}""", File.ReadAllText(Path.Combine(session.DirectoryPath, "config.json")));
                Assert.Equal("not a database", File.ReadAllText(Path.Combine(_directory, "tiger.db")));
            }
            catch (OperationCanceledException ex)
            {
                var owner = TigerOwnershipLock.ReadOwner(session.DirectoryPath);
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
                await process.WaitForExitAsync();
                throw new TimeoutException($"Dashboard PID {process.Id} did not become ready. Owner: {owner}\n{await output}\n{await error}", ex);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
                await process.WaitForExitAsync();
            }
            Assert.Equal("", await error);
            await output;
        }
    }

    private Process CreateProcess(Type application, params string[] arguments)
    {
        var process = new Process();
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
        return process;
    }

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(Type application, params string[] arguments)
    {
        using var process = CreateProcess(application, arguments);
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
