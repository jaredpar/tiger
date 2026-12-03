namespace Tiger.Dashboard;

/// <summary>
/// Composition root and lifetime owner for Tiger's background services. Owns the
/// shared context (config, DB, credential), the <see cref="AzdoClientFactory"/>, the
/// <see cref="ServiceLog"/> and the seven background services plus their wiring.
/// Start order is fixed; <see cref="StopAsync"/> stops every service in reverse
/// start order and then disposes all of them.
/// </summary>
public sealed class TigerRuntime : IAsyncDisposable
{
    /// <summary>
    /// The start/stop/dispose operations of one owned service. Tests can wrap these
    /// via the constructor hook to observe lifecycle calls or inject failures.
    /// </summary>
    internal sealed record ServiceLifecycle(string Name, object Service, Action Start, Func<Task> StopAsync, Action Dispose);

    private enum RuntimeState
    {
        Created,
        Starting,
        Running,
        Stopping,
        Stopped,
    }

    private readonly IReadOnlyList<ServiceLifecycle> _lifecycles;
    private readonly List<ServiceLifecycle> _started = [];
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private readonly Action _disposeDatabase;
    private volatile RuntimeState _state = RuntimeState.Created;

    public TigerContext Context { get; }
    public TigerConfig Config => Context.Config;
    public TigerDatabase Database { get; }
    public AzdoClientFactory ClientFactory { get; }
    public ServiceLog ServiceLog { get; }

    public KnownIssueService KnownIssues { get; }
    public BuildIngestionService Ingestion { get; }
    public BuildAnalysisService Analysis { get; }
    public BuildPoller Poller { get; }
    public HealthAgentService Health { get; }
    public BuildRetentionService Retention { get; }
    public BuildBackfillService Backfill { get; }

    internal IReadOnlyList<ServiceLifecycle> Lifecycles => _lifecycles;

    /// <summary>
    /// True once every service has started and until shutdown begins.
    /// </summary>
    public bool IsRunning => _state == RuntimeState.Running;

    /// <summary>
    /// Creates the runtime for the selected data directory, optionally registering
    /// skills globally for the Copilot CLI. Services are not started.
    /// </summary>
    public static TigerRuntime Create(string? configDirectory = null, bool registerSkills = true)
    {
        var context = TigerUtils.CreateContext(configDirectory);
        if (registerSkills)
        {
            SkillsRegistration.EnsureSkillsRegistered();
        }
        return new TigerRuntime(context);
    }

    /// <summary>
    /// Composes the runtime from an existing context without touching the user profile
    /// (no skills registration). <paramref name="lifecycleHook"/> lets tests wrap each
    /// service's lifecycle operations; <paramref name="serviceLog"/> lets them control log timestamps.
    /// </summary>
    internal TigerRuntime(
        TigerContext context,
        Func<ServiceLifecycle, ServiceLifecycle>? lifecycleHook = null,
        Action<Action>? databaseDisposeHook = null,
        ServiceLog? serviceLog = null,
        AzdoClientFactory? clientFactory = null)
    {
        Context = context;
        Database = context.GetDatabase();
        _disposeDatabase = databaseDisposeHook is null
            ? Database.Dispose
            : () => databaseDisposeHook(Database.Dispose);
        ServiceLog = serviceLog ?? new ServiceLog();
        ClientFactory = clientFactory ?? new AzdoClientFactory(context.AzureCredential);

        var config = context.Config;
        KnownIssues = new KnownIssueService(config, Database, ServiceLog);
        Ingestion = new BuildIngestionService(Database, ClientFactory, ServiceLog);
        Analysis = new BuildAnalysisService(Database, ClientFactory, KnownIssues, ServiceLog, context.ConfigDirectory);
        Poller = new BuildPoller(config, Database, ClientFactory, ServiceLog);
        Health = new HealthAgentService(config, Database, ServiceLog, context.ConfigDirectory);
        Retention = new BuildRetentionService(config, Database, ServiceLog);
        Backfill = new BuildBackfillService(config, Database, Ingestion, ClientFactory, ServiceLog);

        // Discovery -> ingestion -> analysis wiring, established before anything starts.
        Ingestion.OnBuildIngested += Analysis.OnBuildIngested;
        Poller.OnNewBuilds = Ingestion.InsertBuildsAsync;

        ServiceLifecycle[] lifecycles =
        [
            new("KnownIssues", KnownIssues, KnownIssues.Start, KnownIssues.StopAsync, KnownIssues.Dispose),
            new("Ingestion", Ingestion, Ingestion.Start, Ingestion.StopAsync, Ingestion.Dispose),
            new("Analysis", Analysis, Analysis.Start, Analysis.StopAsync, Analysis.Dispose),
            new("Poller", Poller, Poller.Start, Poller.StopAsync, Poller.Dispose),
            new("Health", Health, Health.Start, Health.StopAsync, Health.Dispose),
            new("Retention", Retention, Retention.Start, Retention.StopAsync, Retention.Dispose),
            new("Backfill", Backfill, Backfill.Start, Backfill.StopAsync, Backfill.Dispose),
        ];

        _lifecycles = lifecycleHook is null
            ? lifecycles
            : lifecycles.Select(lifecycleHook).ToArray();
    }

    /// <summary>
    /// Starts all services in order. If a service fails to start, every service that
    /// already started is stopped (reverse order), all services and the database are
    /// disposed and the original exception propagates.
    /// </summary>
    public async Task StartAsync()
    {
        await _stateLock.WaitAsync();
        try
        {
            if (_state != RuntimeState.Created)
            {
                throw new InvalidOperationException($"The runtime cannot be started from state {_state}.");
            }

            _state = RuntimeState.Starting;
            try
            {
                foreach (var lifecycle in _lifecycles)
                {
                    lifecycle.Start();
                    _started.Add(lifecycle);
                }
            }
            catch
            {
                await ShutdownCoreAsync();
                throw;
            }

            _state = RuntimeState.Running;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>
    /// Stops all started services in reverse start order, disposes every service, then
    /// disposes the owned database (releasing pooled SQLite file locks).
    /// Safe to call more than once and before <see cref="StartAsync"/>.
    /// </summary>
    public async Task StopAsync()
    {
        await _stateLock.WaitAsync();
        try
        {
            if (_state == RuntimeState.Stopped)
            {
                return;
            }

            await ShutdownCoreAsync();
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private async Task ShutdownCoreAsync()
    {
        _state = RuntimeState.Stopping;

        // Best effort: a failure in one service must not prevent the others from stopping.
        for (var i = _started.Count - 1; i >= 0; i--)
        {
            var lifecycle = _started[i];
            try
            {
                await lifecycle.StopAsync();
            }
            catch (Exception ex)
            {
                ServiceLog.Error("Runtime", $"Failed to stop {lifecycle.Name}: {ex.Message}");
            }
        }

        _started.Clear();

        for (var i = _lifecycles.Count - 1; i >= 0; i--)
        {
            var lifecycle = _lifecycles[i];
            try
            {
                lifecycle.Dispose();
            }
            catch (Exception ex)
            {
                ServiceLog.Error("Runtime", $"Failed to dispose {lifecycle.Name}: {ex.Message}");
            }
        }

        // The database is disposed last, after every worker that uses it has stopped.
        try
        {
            _disposeDatabase();
        }
        catch (Exception ex)
        {
            ServiceLog.Error("Runtime", $"Failed to dispose Database: {ex.Message}");
        }

        _state = RuntimeState.Stopped;
    }
}
