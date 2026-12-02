using Xunit;

namespace Tiger.Tests;

public class TigerRuntimeTests : IAsyncLifetime
{
    private readonly string _configDir;
    private readonly TigerContext _context;
    private readonly List<string> _events = [];
    private TigerRuntime? _runtime;

    public TigerRuntimeTests()
    {
        _configDir = Path.Combine(Path.GetTempPath(), $"tiger-runtime-test-{Guid.NewGuid()}");
        Directory.CreateDirectory(_configDir);
        var config = new TigerConfig { Sources = [] };
        _context = new TigerContext(_configDir, TigerEnvironment.CreateCredential(), helixToken: null, config);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_runtime is not null)
        {
            await _runtime.StopAsync();
        }

        // The runtime owns and disposes the database; the fixture deliberately does not.
        Directory.Delete(_configDir, recursive: true);
    }

    /// <summary>
    /// Creates a runtime whose lifecycle operations are recorded. Real service
    /// workers are not started, so no network or gh calls happen.
    /// </summary>
    private TigerRuntime CreateRecordingRuntime(
        string? failStartOf = null,
        string? failStopOf = null,
        string? failDisposeOf = null)
    {
        _runtime = new TigerRuntime(
            _context,
            lifecycle => lifecycle with
            {
                Start = () =>
                {
                    _events.Add($"Start {lifecycle.Name}");
                    if (lifecycle.Name == failStartOf)
                    {
                        throw new InvalidOperationException($"{lifecycle.Name} failed to start");
                    }
                },
                StopAsync = async () =>
                {
                    _events.Add($"Stop {lifecycle.Name}");
                    await lifecycle.StopAsync();
                    if (lifecycle.Name == failStopOf)
                    {
                        throw new InvalidOperationException($"{lifecycle.Name} stop boom");
                    }
                },
                Dispose = () =>
                {
                    _events.Add($"Dispose {lifecycle.Name}");
                    lifecycle.Dispose();
                    if (lifecycle.Name == failDisposeOf)
                    {
                        throw new InvalidOperationException($"{lifecycle.Name} dispose boom");
                    }
                },
            },
            disposeDatabase =>
            {
                _events.Add("Dispose Database");
                disposeDatabase();
            });
        return _runtime;
    }

    private string ServiceLogErrors(TigerRuntime runtime) =>
        string.Join("\n", runtime.ServiceLog.GetRecent(500)
            .Where(e => e.Level == ServiceLogLevel.Error)
            .Select(e => $"{e.Service}: {e.Message}"));

    /// <summary>
    /// Deleting the DB file fails on Windows while a pooled SQLite connection still holds it.
    /// </summary>
    private string TryDeleteDatabaseFile()
    {
        try
        {
            File.Delete(_context.DatabasePath);
            return File.Exists(_context.DatabasePath) ? "still exists" : "deleted";
        }
        catch (IOException ex)
        {
            return $"locked: {ex.Message}";
        }
    }

    private string Events() => string.Join("\n", _events);

    [Fact]
    public async Task StartAsync_ComposesSevenServicesOnceAndStartsInOrder()
    {
        var runtime = CreateRecordingRuntime();

        await runtime.StartAsync();

        var lifecycles = runtime.Lifecycles;
        Assert.Equal(
            "KnownIssues, Ingestion, Analysis, Poller, Health, Retention, Backfill",
            string.Join(", ", lifecycles.Select(l => l.Name)));
        Assert.Same(runtime.KnownIssues, lifecycles[0].Service);
        Assert.Same(runtime.Ingestion, lifecycles[1].Service);
        Assert.Same(runtime.Analysis, lifecycles[2].Service);
        Assert.Same(runtime.Poller, lifecycles[3].Service);
        Assert.Same(runtime.Health, lifecycles[4].Service);
        Assert.Same(runtime.Retention, lifecycles[5].Service);
        Assert.Same(runtime.Backfill, lifecycles[6].Service);
        Assert.Equal(7, lifecycles.Select(l => l.Service).Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.Equal("""
            Start KnownIssues
            Start Ingestion
            Start Analysis
            Start Poller
            Start Health
            Start Retention
            Start Backfill
            """.ReplaceLineEndings("\n"), Events());
    }

    [Fact]
    public async Task Wiring_PollerFeedsIngestionAndIngestionNotifiesAnalysis()
    {
        var runtime = CreateRecordingRuntime();

        Assert.Equal(
            new Func<string, string, List<AzdoBuild>, Task>(runtime.Ingestion.InsertBuildsAsync),
            runtime.Poller.OnNewBuilds);

        var build = new AzdoBuild
        {
            Id = 7,
            BuildNumber = "20250101.7",
            DefinitionName = "runtime",
            DefinitionId = 42,
            Status = "completed",
            Result = "failed",
            Uri = "https://dev.azure.com/org/proj/_build/results?buildId=7",
            SourceBranch = "refs/heads/main",
            RepositoryName = "dotnet/runtime",
            FinishTime = DateTime.UtcNow,
        };
        await runtime.Poller.OnNewBuilds!("org", "proj", [build]);
        runtime.Ingestion.RaiseBuildIngested("org", 7);

        var ingestionStatus = runtime.Database.WithCommand(cmd =>
        {
            cmd.CommandText = "SELECT ingestion_status FROM builds WHERE organization = 'org' AND build_id = 7";
            return cmd.ExecuteScalar() as string;
        });
        Assert.Equal("pending", ingestionStatus);
        Assert.Equal("""
            Info Ingestion: #7 runtime 20250101.7 [failed] dotnet/runtime
            Info Worker: Build #7 fully ingested, notifying subscribers.
            Info AnalysisAgent: Build ingestion complete for #7, queuing for analysis check.
            """.ReplaceLineEndings("\n"),
            string.Join("\n", runtime.ServiceLog.GetRecent().Select(e => $"{e.Level} {e.Service}: {e.Message}")));
    }

    [Fact]
    public async Task StartAsync_FailurePartway_StopsStartedServicesInReverseAndDisposesAll()
    {
        var runtime = CreateRecordingRuntime(failStartOf: "Poller");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(runtime.StartAsync);

        Assert.Equal("Poller failed to start", ex.Message);
        Assert.Equal("""
            Start KnownIssues
            Start Ingestion
            Start Analysis
            Start Poller
            Stop Analysis
            Stop Ingestion
            Stop KnownIssues
            Dispose Backfill
            Dispose Retention
            Dispose Health
            Dispose Poller
            Dispose Analysis
            Dispose Ingestion
            Dispose KnownIssues
            Dispose Database
            """.ReplaceLineEndings("\n"), Events());

        _events.Clear();
        await runtime.StopAsync();
        Assert.Equal("", Events());
        Assert.Equal("deleted", TryDeleteDatabaseFile());
    }

    [Fact]
    public async Task StopAsync_StopsAllServicesInReverseOrderThenDisposesOnce()
    {
        var runtime = CreateRecordingRuntime();
        await runtime.StartAsync();
        _events.Clear();

        await runtime.StopAsync();
        await runtime.StopAsync();

        Assert.Equal("""
            Stop Backfill
            Stop Retention
            Stop Health
            Stop Poller
            Stop Analysis
            Stop Ingestion
            Stop KnownIssues
            Dispose Backfill
            Dispose Retention
            Dispose Health
            Dispose Poller
            Dispose Analysis
            Dispose Ingestion
            Dispose KnownIssues
            Dispose Database
            """.ReplaceLineEndings("\n"), Events());
        var restart = await Assert.ThrowsAsync<InvalidOperationException>(runtime.StartAsync);
        Assert.Equal("The runtime cannot be started from state Stopped.", restart.Message);
    }

    [Fact]
    public async Task StopAsync_ServiceStopAndDisposeFailures_ContinueRemainingCleanupAndLog()
    {
        var runtime = CreateRecordingRuntime(failStopOf: "Health", failDisposeOf: "Analysis");
        await runtime.StartAsync();
        _events.Clear();

        await runtime.StopAsync();

        Assert.Equal("""
            Stop Backfill
            Stop Retention
            Stop Health
            Stop Poller
            Stop Analysis
            Stop Ingestion
            Stop KnownIssues
            Dispose Backfill
            Dispose Retention
            Dispose Health
            Dispose Poller
            Dispose Analysis
            Dispose Ingestion
            Dispose KnownIssues
            Dispose Database
            """.ReplaceLineEndings("\n"), Events());
        Assert.Equal("""
            Runtime: Failed to stop Health: Health stop boom
            Runtime: Failed to dispose Analysis: Analysis dispose boom
            """.ReplaceLineEndings("\n"), ServiceLogErrors(runtime));
        Assert.Equal("deleted", TryDeleteDatabaseFile());
    }

    [Fact]
    public async Task StopAsync_ReleasesDatabaseFileLock()
    {
        var runtime = _runtime = new TigerRuntime(_context);
        await runtime.StartAsync();
        runtime.Database.WithCommand(cmd =>
        {
            cmd.CommandText = "SELECT COUNT(*) FROM builds";
            return cmd.ExecuteScalar();
        });

        await runtime.StopAsync();

        Assert.Equal("deleted", TryDeleteDatabaseFile());
    }

    [Fact]
    public async Task RealServices_StartAndStopCleanlyAgainstIsolatedDataDirectory()
    {
        // Smoke check: real workers against an empty config and temp DB/data directory.
        var runtime = _runtime = new TigerRuntime(_context);

        await runtime.StartAsync();
        var running = string.Join(", ",
            runtime.KnownIssues.IsRunning,
            runtime.Ingestion.IsRunning,
            runtime.Analysis.IsRunning,
            runtime.Poller.IsRunning,
            runtime.Health.IsRunning,
            runtime.Retention.IsRunning);
        await runtime.StopAsync();

        Assert.Equal("True, True, True, True, True, True", running);
        Assert.Equal("False, False, False, False, False, False", string.Join(", ",
            runtime.KnownIssues.IsRunning,
            runtime.Ingestion.IsRunning,
            runtime.Analysis.IsRunning,
            runtime.Poller.IsRunning,
            runtime.Health.IsRunning,
            runtime.Retention.IsRunning));
        Assert.Equal("", ServiceLogErrors(runtime));
    }
}
