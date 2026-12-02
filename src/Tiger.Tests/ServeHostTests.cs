using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console.Testing;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Xunit;

namespace Tiger.Tests;

public class ServeHostTests : IDisposable
{
    private readonly string _dataDir;
    private readonly TigerContext _context;
    private readonly List<string> _events = [];
    private int _runtimeCreations;

    public ServeHostTests()
    {
        _dataDir = Path.Combine(Path.GetTempPath(), $"tiger-serve-test-{Guid.NewGuid()}");
        Directory.CreateDirectory(_dataDir);
        _context = new TigerContext(_dataDir, TigerEnvironment.CreateCredential(), helixToken: null, new TigerConfig { Sources = [] });
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dataDir, recursive: true);
    }

    private void Record(string message)
    {
        lock (_events)
        {
            _events.Add(message);
        }
    }

    private string Events()
    {
        lock (_events)
        {
            return string.Join("\n", _events);
        }
    }

    /// <summary>
    /// Runtime factory whose service lifecycles are recorded instead of running real workers.
    /// </summary>
    private Func<IServiceProvider, TigerRuntime> RecordingRuntime(Action<string>? onStart = null) => _ =>
    {
        Interlocked.Increment(ref _runtimeCreations);
        Record("Create runtime");
        return new TigerRuntime(_context, lifecycle => lifecycle with
        {
            Start = () =>
            {
                onStart?.Invoke(lifecycle.Name);
                Record($"Start {lifecycle.Name}");
            },
            StopAsync = async () =>
            {
                Record($"Stop {lifecycle.Name}");
                await lifecycle.StopAsync();
            },
            Dispose = lifecycle.Dispose,
        });
    };

    private static async Task<string> DescribeAsync(HttpResponseMessage response) =>
        $"{(int)response.StatusCode} {response.Content.Headers.ContentType}\n{await response.Content.ReadAsStringAsync()}";

    /// <summary>
    /// The serve pipeline only accepts loopback Host headers for its port, so in-memory
    /// clients address it as 127.0.0.1:{port}.
    /// </summary>
    private static HttpClient CreateClient(WebApplication app)
    {
        var client = app.GetTestClient();
        client.BaseAddress = new Uri(ServeHost.GetUrl(ServeHost.DefaultPort));
        return client;
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private const string StartedEvents = """
        Create runtime
        Start KnownIssues
        Start Ingestion
        Start Analysis
        Start Poller
        Start Health
        Start Retention
        Start Backfill
        """;

    private const string StoppedEvents = """
        Stop Backfill
        Stop Retention
        Stop Health
        Stop Poller
        Stop Analysis
        Stop Ingestion
        Stop KnownIssues
        """;

    [Fact]
    public async Task Readiness_ReturnsReadyWhenRuntimeRunning()
    {
        await using var app = ServeHost.Build(ServeHost.DefaultPort, RecordingRuntime(), web => web.UseTestServer());
        await app.StartAsync();

        var response = await CreateClient(app).GetAsync(ServeHost.ReadinessPath);

        Assert.Equal("""
            200 text/plain; charset=utf-8
            ready

            """.ReplaceLineEndings("\n"), await DescribeAsync(response));
        await app.StopAsync();
    }

    [Fact]
    public async Task Readiness_NotReadyWhileRuntimeIsStarting()
    {
        using var release = new ManualResetEventSlim(false);
        using var blocked = new ManualResetEventSlim(false);
        await using var app = ServeHost.Build(ServeHost.DefaultPort, RecordingRuntime(name =>
        {
            if (name == "KnownIssues")
            {
                blocked.Set();
                release.Wait();
            }
        }), web => web.UseTestServer());

        var start = Task.Run(() => app.StartAsync());
        Assert.True(blocked.Wait(TimeSpan.FromSeconds(30)));
        var client = CreateClient(app);

        var starting = await client.GetAsync(ServeHost.ReadinessPath);
        release.Set();
        await start;
        var started = await client.GetAsync(ServeHost.ReadinessPath);

        Assert.Equal("""
            503 text/plain; charset=utf-8
            not ready

            """.ReplaceLineEndings("\n"), await DescribeAsync(starting));
        Assert.Equal("""
            200 text/plain; charset=utf-8
            ready

            """.ReplaceLineEndings("\n"), await DescribeAsync(started));
        await app.StopAsync();
    }

    [Fact]
    public async Task HostedAdapter_StartsRuntimeAfterHostStartAndStopsItOnHostStop()
    {
        await using var app = ServeHost.Build(ServeHost.DefaultPort, RecordingRuntime(), web => web.UseTestServer());

        Assert.Equal(0, _runtimeCreations);
        await app.StartAsync();
        var runtime = app.Services.GetRequiredService<TigerRuntime>();
        Assert.Equal(StartedEvents.ReplaceLineEndings("\n"), Events());
        Assert.True(runtime.IsRunning);
        _events.Clear();

        await app.StopAsync();

        Assert.Equal(StoppedEvents.ReplaceLineEndings("\n"), Events());
        Assert.False(runtime.IsRunning);
        Assert.Equal(1, _runtimeCreations);
    }

    [Fact]
    public async Task Kestrel_BindsOnlyLoopbackEvenWhenConfigurationTriesToWidenIt()
    {
        var port = GetFreePort();
        var listeningWhenRuntimeCreated = "unknown";
        var factory = RecordingRuntime();
        await using var app = ServeHost.Build(
            port,
            sp =>
            {
                using var probe = new TcpClient();
                probe.Connect(IPAddress.Loopback, port);
                listeningWhenRuntimeCreated = probe.Connected ? "listening" : "not listening";
                return factory(sp);
            },
            web => web
                .UseSetting(WebHostDefaults.ServerUrlsKey, "http://0.0.0.0:0;http://[::]:0")
                .UseSetting("Kestrel:Endpoints:Wide:Url", "http://0.0.0.0:0"));

        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        using var client = new HttpClient();
        var response = await client.GetAsync($"http://127.0.0.1:{port}{ServeHost.ReadinessPath}");

        Assert.Equal($"http://127.0.0.1:{port}", string.Join(", ", addresses));
        Assert.Equal("listening", listeningWhenRuntimeCreated);
        Assert.Equal("""
            200 text/plain; charset=utf-8
            ready

            """.ReplaceLineEndings("\n"), await DescribeAsync(response));
        await app.StopAsync();
    }

    [Fact]
    public async Task RunAsync_BusyPort_FailsFastWithoutCreatingRuntimeAndReleasesLock()
    {
        using var occupant = new TcpListener(IPAddress.Loopback, 0);
        occupant.Start();
        var port = ((IPEndPoint)occupant.LocalEndpoint).Port;
        var console = new TestConsole().Width(500);

        var exitCode = await ServeHost.RunAsync(console, _dataDir, port, RecordingRuntime(), CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            $"Error: Port {port} on 127.0.0.1 is already in use. Stop the process using it or choose another port with `dashboard --port <n>`.",
            console.Output.Trim());
        Assert.Equal(0, _runtimeCreations);
        Assert.False(File.Exists(Path.Combine(_dataDir, TigerOwnershipLock.OwnerFileName)));
        Assert.True(TigerOwnershipLock.TryAcquire(_dataDir, TigerOwnerInfo.ForCurrentProcess(TigerOwnerInfo.ServeMode), out var reacquired, out _));
        reacquired!.Dispose();
    }

    [Fact]
    public async Task RunAsync_OwnedDataDirectory_RejectsWithoutBindingOrCreatingRuntime()
    {
        var owner = new TigerOwnerInfo(4321, TigerOwnerInfo.DashboardMode, null, DateTimeOffset.Parse("2026-11-19T19:14:34Z"));
        Assert.True(TigerOwnershipLock.TryAcquire(_dataDir, owner, out var held, out _));
        using (held)
        {
            var port = GetFreePort();
            var console = new TestConsole().Width(500);

            var exitCode = await ServeHost.RunAsync(console, _dataDir, port, RecordingRuntime(), CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.Equal(
                $"Error: Tiger dashboard (PID 4321) already owns {_dataDir}. Stop it before starting dashboard or running dashboard reset.",
                console.Output.Trim());
            Assert.Equal(0, _runtimeCreations);
            using var probe = new TcpListener(IPAddress.Loopback, port);
            probe.Start();
        }
    }

    [Fact]
    public async Task RunAsync_ServesUntilCancelledThenStopsRuntimeAndReleasesResources()
    {
        var port = GetFreePort();
        var console = new TestConsole().Width(500);
        using var cts = new CancellationTokenSource();

        var run = ServeHost.RunAsync(console, _dataDir, port, RecordingRuntime(), cts.Token);
        using var client = new HttpClient();
        var ready = "";
        for (var i = 0; i < 300 && ready != "ready\n"; i++)
        {
            try
            {
                ready = await client.GetStringAsync($"http://127.0.0.1:{port}{ServeHost.ReadinessPath}");
            }
            catch (HttpRequestException)
            {
                await Task.Delay(100);
            }
        }

        var owner = TigerOwnershipLock.ReadOwner(_dataDir);
        cts.Cancel();
        var exitCode = await run;

        Assert.Equal("ready\n", ready);
        Assert.Equal($"{Environment.ProcessId} dashboard http://127.0.0.1:{port}", $"{owner!.Pid} {owner.Mode} {owner.Url}");
        Assert.Equal(0, exitCode);
        Assert.Equal($"""
            Tiger is serving at http://127.0.0.1:{port}
            Data directory: {_dataDir}
            Press Ctrl+C to stop.
            Dashboard stopped.
            """.ReplaceLineEndings("\n"), console.Output.ReplaceLineEndings("\n").Trim());
        Assert.Equal((StartedEvents + "\n" + StoppedEvents).ReplaceLineEndings("\n"), Events());
        Assert.False(File.Exists(Path.Combine(_dataDir, TigerOwnershipLock.OwnerFileName)));
        Assert.True(TigerOwnershipLock.TryAcquire(_dataDir, TigerOwnerInfo.ForCurrentProcess(TigerOwnerInfo.ServeMode), out var reacquired, out _));
        reacquired!.Dispose();
        using var portProbe = new TcpListener(IPAddress.Loopback, port);
        portProbe.Start();
    }

    [Fact]
    public async Task HeadlessRuntime_DiscoversIngestsAndAnalyzesWithoutPageRequests()
    {
        _context.Config.PollIntervalSeconds = 1;
        _context.Config.Sources = [new() { Organization = "fixture", Project = "public" }];
        var analyzed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var evaluated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = ServeHost.Build(ServeHost.DefaultPort, _ =>
        {
            var runtime = new TigerRuntime(_context,
                clientFactory: new AzdoClientFactory((org, project) => AzdoClient.Create(new DiscoveryHandler(), org, project)));
            runtime.Analysis.AnalyzerOverride = (org, id, _, full, _) =>
            {
                Assert.False(full);
                runtime.Database.UpdateBuildAnalysis(org, id, "complete", diagnosisSummary: "Controlled diagnosis");
                analyzed.TrySetResult();
                return Task.CompletedTask;
            };
            runtime.Health.EvaluatorOverride = (_, _) =>
            {
                evaluated.TrySetResult();
                return Task.FromResult(("# Transcript", "# State"));
            };
            return runtime;
        }, web => web.UseTestServer());
        await app.StartAsync();
        await analyzed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var runtime = app.Services.GetRequiredService<TigerRuntime>();
        await runtime.Health.RequestEvaluationAsync("owner/fixture", "fixture-CI");
        await evaluated.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("""
            20:complete
            """, runtime.Database.WithCommand(command =>
        {
            command.CommandText = "SELECT build_id || ':' || ingestion_status FROM builds";
            return command.ExecuteScalar() as string;
        }));
        Assert.Equal("complete:Controlled diagnosis",
            $"{runtime.Database.GetBuildAnalysis("fixture", 20)!.Status}:{runtime.Database.GetBuildAnalysis("fixture", 20)!.DiagnosisSummary}");
        Assert.Equal("True,True,True,True,True,True",
            string.Join(",", runtime.KnownIssues.IsRunning, runtime.Ingestion.IsRunning, runtime.Analysis.IsRunning,
                runtime.Poller.IsRunning, runtime.Health.IsRunning, runtime.Retention.IsRunning));
        Assert.Equal("ready\n", await CreateClient(app).GetStringAsync("/ready"));

        await app.StopAsync();

        Assert.Equal("False,False,False,False,False,False",
            string.Join(",", runtime.KnownIssues.IsRunning, runtime.Ingestion.IsRunning, runtime.Analysis.IsRunning,
                runtime.Poller.IsRunning, runtime.Health.IsRunning, runtime.Retention.IsRunning));
        using var database = File.Open(_context.DatabasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private sealed class DiscoveryHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var json = path.EndsWith("/builds", StringComparison.Ordinal)
                ? JsonSerializer.Serialize(new
                {
                    value = new[]
                    {
                        new
                        {
                            id = 20, buildNumber = "discovered", status = "completed", result = "failed",
                            sourceBranch = "refs/heads/main", finishTime = DateTime.UtcNow,
                            uri = "https://dev.azure.com/fixture/public/_build/results?buildId=20",
                            definition = new { id = 1, name = "fixture-CI" },
                            repository = new { id = "owner/fixture", type = "GitHub" },
                        },
                    },
                })
                : path.EndsWith("/timeline", StringComparison.Ordinal) ? """{"records":[]}""" : """{"value":[]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }
}
