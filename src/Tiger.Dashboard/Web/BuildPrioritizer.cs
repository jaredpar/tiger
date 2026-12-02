using System.Collections.Concurrent;

namespace Tiger.Dashboard.Web;

/// <summary>
/// Prioritizes ingestion of incomplete builds shown in the web (BLD-1) without enqueueing the
/// same build again on every page refresh: a build is sent to
/// <see cref="BuildIngestionService.PrioritizeBuild"/> at most once per <see cref="Cooldown"/>.
/// Shared by every request in the process.
/// </summary>
internal sealed class BuildPrioritizer(TimeProvider timeProvider)
{
    /// <summary>
    /// How long a prioritized build is not prioritized again. Long enough that refreshing does
    /// not pile up queue entries; short enough that a build still waiting after a busy period
    /// is moved forward again when someone looks at it.
    /// </summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(5);

    private const int PruneThreshold = 1000;

    // AzDO build IDs are unique within an organization (the builds table key and the identity
    // PrioritizeBuild takes), so the project is not part of the key.
    private readonly ConcurrentDictionary<(string Organization, int BuildId), DateTimeOffset> _lastRequested = new();

    /// <summary>
    /// True when ingestion of a build in this state can be moved forward: pending builds, and
    /// failed builds awaiting retry. Running, complete and abandoned builds cannot be claimed.
    /// </summary>
    public static bool CanPrioritize(string ingestionStatus) => ingestionStatus is "pending" or "failed";

    /// <summary>
    /// Prioritizes the eligible builds, in the given (display) order, that were not prioritized
    /// within the cooldown. Returns how many were enqueued.
    /// </summary>
    public int Prioritize(BuildIngestionService ingestion, IEnumerable<BuildSummary> builds)
    {
        var now = timeProvider.GetUtcNow();
        var count = 0;
        foreach (var build in builds)
        {
            if (!CanPrioritize(build.IngestionStatus))
            {
                continue;
            }

            var key = (build.Organization, build.BuildId);
            var claimed = false;
            _lastRequested.AddOrUpdate(
                key,
                _ =>
                {
                    claimed = true;
                    return now;
                },
                (_, last) =>
                {
                    claimed = now - last >= Cooldown;
                    return claimed ? now : last;
                });

            if (claimed)
            {
                ingestion.PrioritizeBuild(build.Organization, build.BuildId);
                count++;
            }
        }

        if (_lastRequested.Count > PruneThreshold)
        {
            foreach (var entry in _lastRequested)
            {
                if (now - entry.Value >= Cooldown)
                {
                    _lastRequested.TryRemove(entry);
                }
            }
        }

        return count;
    }
}
