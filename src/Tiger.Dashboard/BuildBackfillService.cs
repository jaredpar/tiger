using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Tiger.Dashboard;

/// <summary>
/// Persistent background service that fills gaps in the build database.
/// Runs an initial backfill on startup, then waits for requests triggered
/// by configuration changes. Only one backfill runs at a time — if a
/// request arrives mid-backfill, it runs again after the current one completes.
/// </summary>
public sealed class BuildBackfillService : IDisposable
{
    private readonly TigerConfig _config;
    private readonly TigerDatabase _db;
    private readonly BuildIngestionService _ingestion;
    private readonly AzdoClientFactory _clientFactory;
    private readonly ServiceLog _log;
    private readonly Channel<BackfillMode> _channel = Channel.CreateUnbounded<BackfillMode>();
    private CancellationTokenSource? _cts;
    private Task? _runTask;

    private enum BackfillMode { Fast, Full }

    public BuildBackfillService(
        TigerConfig config,
        TigerDatabase db,
        BuildIngestionService ingestion,
        AzdoClientFactory clientFactory,
        ServiceLog log)
    {
        _config = config;
        _db = db;
        _ingestion = ingestion;
        _clientFactory = clientFactory;
        _log = log;

        // Queue initial fast backfill
        _channel.Writer.TryWrite(BackfillMode.Fast);
    }

    /// <summary>
    /// Starts the background loop. Returns immediately.
    /// </summary>
    public void Start()
    {
        if (_runTask is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _runTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    /// <summary>
    /// Signals the service to run a full backfill using the entire backfill
    /// window instead of the watermark, since new sources may have been added.
    /// If one is already in progress, another will run after it completes.
    /// </summary>
    public void RequestBackfill()
    {
        _channel.Writer.TryWrite(BackfillMode.Full);
    }

    /// <summary>
    /// Backfill requests waiting for the background loop (including the initial one until it
    /// starts). Requests coalesce, so this is not a count of future passes.
    /// </summary>
    internal int QueuedRequests => _channel.Reader.Count;

    public async Task StopAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync();
        }

        if (_runTask is not null)
        {
            try
            {
                await _runTask;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    public void Dispose()
    {
        _cts?.Dispose();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var reader = _channel.Reader;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Wait for at least one request
                var mode = await reader.ReadAsync(ct);

                // Drain any queued requests, upgrading to Full if any request is Full
                while (reader.TryRead(out var next))
                {
                    if (next == BackfillMode.Full)
                    {
                        mode = BackfillMode.Full;
                    }
                }

                await BackfillAsync(mode == BackfillMode.Full, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Error("Backfill", $"Unexpected error: {ex.Message}");
            }
        }
    }

    private async Task<int> BackfillAsync(bool forceFullWindow, CancellationToken ct)
    {
        _log.Info("Backfill", "Starting backfill...");
        var totalRegistered = 0;

        foreach (var source in _config.Sources)
        {
            if (ct.IsCancellationRequested)
            {
                break;
            }

            try
            {
                var count = await BackfillSourceAsync(source, forceFullWindow, ct);
                totalRegistered += count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.Error("Backfill",
                    $"Failed for {source.Organization}/{source.Project}: {ex.Message}");
            }
        }

        _log.Success("Backfill", $"Complete — {totalRegistered} builds registered");
        return totalRegistered;
    }

    internal async Task<int> BackfillSourceAsync(AzdoSource source, bool forceFullWindow, CancellationToken ct)
    {
        DateTime since;
        if (forceFullWindow)
        {
            since = DateTime.UtcNow - TimeSpan.FromDays(_config.BackfillDays);
        }
        else
        {
            var lastPollTime = GetLastPollTime(source.Organization, source.Project);
            since = lastPollTime ?? DateTime.UtcNow - TimeSpan.FromDays(_config.BackfillDays);
        }

        _log.Info("Backfill",
            $"{source.Organization}/{source.Project} — fetching builds since {TigerUtils.FormatLocalTime(since)}");

        var client = _clientFactory.Create(source.Organization, source.Project);

        // If repositories are configured, query per-repo; otherwise query all
        List<AzdoBuild> builds;
        if (source.Repositories.Count > 0)
        {
            builds = [];
            foreach (var repo in source.Repositories)
            {
                _log.Info("Backfill", $"  Querying {repo} ({source.RepositoryType})...");
                var repoBuilds = await client.GetCompletedBuildsSinceAsync(since, repositoryId: repo, repositoryType: source.RepositoryType, ct: ct);
                builds.AddRange(repoBuilds);
            }
        }
        else
        {
            builds = await client.GetCompletedBuildsSinceAsync(since, ct: ct);
        }

        // Filter out builds we already have
        var existingIds = GetExistingBuildIds(source.Organization, source.Project);
        var newBuilds = builds.Where(b => !existingIds.Contains(b.Id)).ToList();

        if (newBuilds.Count == 0)
        {
            _log.Info("Backfill", $"{source.Organization}/{source.Project} — no new builds");
            return 0;
        }

        _log.Info("Backfill",
            $"{source.Organization}/{source.Project} — registering {newBuilds.Count} new builds");

        // Register in batches
        var registered = 0;
        foreach (var batch in Batch(newBuilds, 10))
        {
            ct.ThrowIfCancellationRequested();
            await _ingestion.InsertBuildsAsync(source.Organization, source.Project, batch);
            registered += batch.Count;
            _log.Info("Backfill",
                $"{source.Organization}/{source.Project} — {registered}/{newBuilds.Count} builds registered");
        }

        // Update watermark to the highest build ID if it's newer
        var maxBuildId = newBuilds.Max(b => b.Id);
        var currentWatermark = GetWatermark(source.Organization, source.Project);
        if (maxBuildId > currentWatermark)
        {
            SetWatermark(source.Organization, source.Project, maxBuildId);
        }

        _log.Success("Backfill",
            $"{source.Organization}/{source.Project} — done ({registered} builds registered)");
        return registered;
    }

    private DateTime? GetLastPollTime(string organization, string project)
    {
        return _db.WithCommand(cmd =>
        {
            cmd.CommandText = """
                SELECT last_poll_time FROM poll_watermarks
                WHERE organization = @org AND project = @proj
                """;
            cmd.Parameters.AddWithValue("@org", organization);
            cmd.Parameters.AddWithValue("@proj", project);
            var result = cmd.ExecuteScalar();
            if (result is string s && DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var dt))
            {
                return (DateTime?)dt;
            }
            return null;
        });
    }

    private HashSet<int> GetExistingBuildIds(string organization, string project)
    {
        return _db.WithCommand(cmd =>
        {
            var ids = new HashSet<int>();
            cmd.CommandText = """
                SELECT build_id FROM builds
                WHERE organization = @org AND project = @proj
                """;
            cmd.Parameters.AddWithValue("@org", organization);
            cmd.Parameters.AddWithValue("@proj", project);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                ids.Add(reader.GetInt32(0));
            }
            return ids;
        });
    }

    private int GetWatermark(string organization, string project)
    {
        return _db.WithCommand(cmd =>
        {
            cmd.CommandText = """
                SELECT last_build_id FROM poll_watermarks
                WHERE organization = @org AND project = @proj
                """;
            cmd.Parameters.AddWithValue("@org", organization);
            cmd.Parameters.AddWithValue("@proj", project);
            var result = cmd.ExecuteScalar();
            return result is not null ? Convert.ToInt32(result) : 0;
        });
    }

    private void SetWatermark(string organization, string project, int buildId)
    {
        _db.WithCommand(cmd =>
        {
            cmd.CommandText = """
                INSERT INTO poll_watermarks (organization, project, last_build_id, last_poll_time)
                VALUES (@org, @proj, @buildId, datetime('now'))
                ON CONFLICT (organization, project) DO UPDATE SET
                    last_build_id = MAX(last_build_id, @buildId),
                    last_poll_time = datetime('now')
                """;
            cmd.Parameters.AddWithValue("@org", organization);
            cmd.Parameters.AddWithValue("@proj", project);
            cmd.Parameters.AddWithValue("@buildId", buildId);
            cmd.ExecuteNonQuery();
        });
    }

    private static List<List<T>> Batch<T>(List<T> items, int batchSize)
    {
        var batches = new List<List<T>>();
        for (var i = 0; i < items.Count; i += batchSize)
            batches.Add(items.GetRange(i, Math.Min(batchSize, items.Count - i)));
        return batches;
    }
}
