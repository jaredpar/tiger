using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Spectre.Console.Testing;
using Xunit;

namespace Tiger.Tests;

public sealed partial class SessionHostTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tiger-session-host-{Guid.NewGuid():N}");

    public SessionHostTests()
    {
        Directory.CreateDirectory(_root);
        new TigerConfig { Sources = [] }.Save(_root);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    private static TigerRuntime CreateRuntime(string directory) =>
        new(new TigerContext(directory, TigerEnvironment.CreateCredential(), null, TigerConfig.Load(directory)),
            lifecycle => lifecycle with { Start = () => { } });

    private static async Task<string> WaitForReadyAsync(Task<int> run, string directory, TestConsole console)
    {
        using var client = new HttpClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!timeout.IsCancellationRequested)
        {
            if (run.IsCompleted)
            {
                throw new InvalidOperationException($"Host exited with {await run}: {console.Output}");
            }
            if (TigerOwnershipLock.ReadOwner(directory)?.Url is { } url)
            {
                try
                {
                    if (await client.GetStringAsync(url + "/ready", timeout.Token) == "ready\n")
                    {
                        return url;
                    }
                }
                catch (HttpRequestException)
                {
                    // The initial owner URL can be published before the listener starts.
                }
            }
            await Task.Delay(20, timeout.Token);
        }
        throw new TimeoutException(console.Output);
    }

    private static void Execute(string directory, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(directory, "tiger.db")}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string ReadMarker(string directory)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(directory, "tiger.db")}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM fixture_marker";
        return (string)command.ExecuteScalar()!;
    }

    private static async Task<string> ReadConfigurationContextAsync(string url)
    {
        using var client = new HttpClient();
        var body = await client.GetStringAsync(url + "/config");
        return BetweenTagsRegex().Replace(ConfigurationContextRegex().Match(body).Value, "");
    }

    [GeneratedRegex("<div class=\"config-intro\">.*?</div>", RegexOptions.Singleline)]
    private static partial Regex ConfigurationContextRegex();

    [GeneratedRegex(@"(?<=>)\s+(?=<)")]
    private static partial Regex BetweenTagsRegex();

    [Fact]
    public async Task MainAndTwoSessions_Coexist_AndSessionRestartReusesDataAndUrl()
    {
        var first = new DashboardSession(_root, "first");
        var second = new DashboardSession(_root, "second");
        var console = new TestConsole().Width(500);
        var secondConsole = new TestConsole().Width(500);
        var mainConsole = new TestConsole().Width(500);
        using var firstStop = new CancellationTokenSource();
        using var secondStop = new CancellationTokenSource();
        using var mainStop = new CancellationTokenSource();
        Task<int>? restarted = null;
        using var restartStop = new CancellationTokenSource();
        var mainRun = ServeHost.RunAsync(mainConsole, _root, 0,
            _ => CreateRuntime(_root), mainStop.Token);
        var firstRun = ServeHost.RunAsync(console, first.DirectoryPath, 0,
            _ => CreateRuntime(first.DirectoryPath), firstStop.Token, session: first);
        var secondRun = ServeHost.RunAsync(secondConsole, second.DirectoryPath, 0,
            _ => CreateRuntime(second.DirectoryPath), secondStop.Token, session: second);

        try
        {
            var mainUrl = await WaitForReadyAsync(mainRun, _root, mainConsole);
            var firstUrl = await WaitForReadyAsync(firstRun, first.DirectoryPath, console);
            var secondUrl = await WaitForReadyAsync(secondRun, second.DirectoryPath, secondConsole);
            Assert.Equal(3, new[] { mainUrl, firstUrl, secondUrl }.Distinct().Count());
            Assert.Equal("""
                <div class="config-intro"><p>Manage what Tiger monitors and how long it keeps build data.</p></div>
                """, await ReadConfigurationContextAsync(mainUrl));
            Assert.Equal("""
                <div class="config-intro"><p>Manage what Tiger monitors and how long it keeps build data.</p><span class="config-session">Session: first</span></div>
                """, await ReadConfigurationContextAsync(firstUrl));
            Assert.Equal("""
                <div class="config-intro"><p>Manage what Tiger monitors and how long it keeps build data.</p><span class="config-session">Session: second</span></div>
                """, await ReadConfigurationContextAsync(secondUrl));
            Execute(_root, "CREATE TABLE fixture_marker (value TEXT); INSERT INTO fixture_marker VALUES ('main')");
            Execute(first.DirectoryPath, "CREATE TABLE fixture_marker (value TEXT); INSERT INTO fixture_marker VALUES ('first')");
            Execute(second.DirectoryPath, "CREATE TABLE fixture_marker (value TEXT); INSERT INTO fixture_marker VALUES ('second')");
            new TigerConfig { Sources = [], BackfillDays = 5 }.Save(first.DirectoryPath);

            var rejectedConsole = new TestConsole().Width(500);
            Assert.Equal(1, await ServeHost.RunAsync(rejectedConsole, first.DirectoryPath, 0,
                _ => throw new InvalidOperationException("Duplicate runtime"), CancellationToken.None,
                session: new DashboardSession(_root, "FIRST")));
            Assert.Equal($"Error: Tiger dashboard (PID {Environment.ProcessId}, {firstUrl}) already owns {first.DirectoryPath}. Stop it before starting dashboard or running dashboard reset.",
                rejectedConsole.Output.Trim());
            Assert.Equal(1, ResetCommand.Reset(new TestConsole(), first.DirectoryPath));

            await firstStop.CancelAsync();
            Assert.Equal(0, await firstRun);
            Assert.Equal($"""
                Session: first
                Tiger is serving at {firstUrl}
                Data directory: {first.DirectoryPath}
                Press Ctrl+C to stop.
                Dashboard stopped.
                """.ReplaceLineEndings("\n"), console.Output.ReplaceLineEndings("\n").Trim());
            var restartConsole = new TestConsole().Width(500);
            var resumed = new DashboardSession(_root, "FIRST");
            restarted = ServeHost.RunAsync(restartConsole, resumed.DirectoryPath, 0,
                _ => CreateRuntime(resumed.DirectoryPath), restartStop.Token, session: resumed);
            Assert.Equal(firstUrl, await WaitForReadyAsync(restarted, resumed.DirectoryPath, restartConsole));
            Assert.Equal("main,first,second", $"{ReadMarker(_root)},{ReadMarker(first.DirectoryPath)},{ReadMarker(second.DirectoryPath)}");
            Assert.Equal("14,5,14", $"{TigerConfig.Load(_root).BackfillDays},{TigerConfig.Load(first.DirectoryPath).BackfillDays},{TigerConfig.Load(second.DirectoryPath).BackfillDays}");
            using var client = new HttpClient();
            Assert.Equal("ready\n", await client.GetStringAsync(mainUrl + "/ready"));
            Assert.Equal("ready\n", await client.GetStringAsync(secondUrl + "/ready"));
            using var wrongHost = new HttpRequestMessage(HttpMethod.Get, firstUrl + "/ready");
            wrongHost.Headers.Host = new Uri(secondUrl).Authority;
            using var rejected = await client.SendAsync(wrongHost);
            Assert.Equal("400 invalid host\n", $"{(int)rejected.StatusCode} {await rejected.Content.ReadAsStringAsync()}");
        }
        finally
        {
            await firstStop.CancelAsync();
            await secondStop.CancelAsync();
            await mainStop.CancelAsync();
            await restartStop.CancelAsync();
            await Task.WhenAll(new[] { mainRun, firstRun, secondRun }.Concat(restarted is null ? [] : new[] { restarted }));
        }
    }

    [Fact]
    public async Task OutdatedSessionSchema_ReportsSessionScopedReset_WithoutCreatingRuntime()
    {
        var session = new DashboardSession(_root, "old-schema");
        Assert.True(TigerOwnershipLock.TryAcquire(session.DirectoryPath,
            TigerOwnerInfo.ForCurrentProcess(TigerOwnerInfo.DashboardMode), out var held, out _));
        using (held)
        {
            session.Initialize(0);
            using var database = TigerDatabase.Open(Path.Combine(session.DirectoryPath, "tiger.db"));
            database.WithCommand(command =>
            {
                command.CommandText = $"PRAGMA user_version = {TigerDatabase.CurrentSchemaVersion - 1}";
                command.ExecuteNonQuery();
            });
        }
        var console = new TestConsole().Width(1000);
        Assert.Equal(1, await ServeHost.RunAsync(console, session.DirectoryPath, 0,
            _ => throw new InvalidOperationException("Runtime must not be created"), CancellationToken.None,
            session: session));
        Assert.Equal($"""
            Error: Database schema is outdated (v{TigerDatabase.CurrentSchemaVersion - 1} → v{TigerDatabase.CurrentSchemaVersion}): {Path.Combine(session.DirectoryPath, "tiger.db")}.
            Back up the database, then run `dashboard reset --session old-schema` to delete it and its SQLite sidecars. Config, reports and logs are preserved. Start dashboard again to recreate the database.
            """.ReplaceLineEndings("\n"), console.Output.ReplaceLineEndings("\n").Trim());
        Assert.Equal(TigerDatabase.CurrentSchemaVersion - 1,
            TigerDatabase.GetExistingSchemaVersion(Path.Combine(session.DirectoryPath, "tiger.db")));
    }

    [Fact]
    public async Task FailedRuntimeStartup_PreservesRememberedPortAndReleasesListenerAndOwnership()
    {
        var session = new DashboardSession(_root, "failed");
        Assert.True(TigerOwnershipLock.TryAcquire(session.DirectoryPath,
            TigerOwnerInfo.ForCurrentProcess(TigerOwnerInfo.DashboardMode), out var held, out _));
        using (held)
        {
            session.Initialize(0);
            session.RememberPort(5301);
        }
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        var newPort = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        var metadataPath = Path.Combine(session.DirectoryPath, DashboardSession.MetadataFileName);
        var before = File.ReadAllText(metadataPath);
        var console = new TestConsole().Width(500);
        Assert.Equal(1, await ServeHost.RunAsync(console, session.DirectoryPath, newPort,
            _ => throw new InvalidOperationException("Controlled runtime startup failure"), CancellationToken.None,
            session: session));
        Assert.Equal($"Error: Failed to start dashboard on {ServeHost.GetUrl(newPort)}: Controlled runtime startup failure",
            console.Output.Trim());
        Assert.Equal(before, File.ReadAllText(metadataPath));
        Assert.True(TigerOwnershipLock.TryAcquire(session.DirectoryPath,
            TigerOwnerInfo.ForCurrentProcess(TigerOwnerInfo.DashboardMode), out var reacquired, out _));
        reacquired!.Dispose();
        using var probe = new TcpListener(IPAddress.Loopback, newPort);
        probe.Start();
    }

    [Fact]
    public async Task BusyRememberedAndExplicitPorts_DoNotCreateRuntimeOrChangeRememberedPort()
    {
        var session = new DashboardSession(_root, "busy");
        using var occupant = new TcpListener(IPAddress.Loopback, 0);
        occupant.Start();
        var busyPort = ((IPEndPoint)occupant.LocalEndpoint).Port;
        Assert.True(TigerOwnershipLock.TryAcquire(session.DirectoryPath,
            TigerOwnerInfo.ForCurrentProcess(TigerOwnerInfo.DashboardMode), out var held, out _));
        using (held)
        {
            session.Initialize(0);
            session.RememberPort(busyPort);
        }
        var metadataPath = Path.Combine(session.DirectoryPath, DashboardSession.MetadataFileName);
        var before = File.ReadAllText(metadataPath);
        foreach (var requested in new[] { 0, busyPort })
        {
            var console = new TestConsole().Width(500);
            Assert.Equal(1, await ServeHost.RunAsync(console, session.DirectoryPath, requested,
                _ => throw new InvalidOperationException("Runtime must not be created"), CancellationToken.None,
                session: new DashboardSession(_root, "busy")));
            Assert.Equal($"Error: Port {busyPort} on 127.0.0.1 is already in use. Stop the process using it or choose another port with `dashboard --session busy --port <n>`.",
                console.Output.Trim());
            Assert.Equal(before, File.ReadAllText(metadataPath));
            Assert.False(File.Exists(Path.Combine(session.DirectoryPath, "tiger.db")));
        }
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        var newPort = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        using var stop = new CancellationTokenSource();
        var replacementConsole = new TestConsole().Width(500);
        var run = ServeHost.RunAsync(replacementConsole, session.DirectoryPath, newPort,
            _ => CreateRuntime(session.DirectoryPath), stop.Token, session: new DashboardSession(_root, "busy"));
        try
        {
            Assert.Equal(ServeHost.GetUrl(newPort), await WaitForReadyAsync(run, session.DirectoryPath, replacementConsole));
        }
        finally
        {
            await stop.CancelAsync();
            await run;
        }
        var resumed = new DashboardSession(_root, "busy");
        Assert.True(TigerOwnershipLock.TryAcquire(session.DirectoryPath,
            TigerOwnerInfo.ForCurrentProcess(TigerOwnerInfo.DashboardMode), out var ownership, out _));
        using (ownership)
        {
            Assert.Equal(newPort, resumed.Initialize(0));
        }
    }
}
