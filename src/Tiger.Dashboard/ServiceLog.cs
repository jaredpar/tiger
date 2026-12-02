namespace Tiger.Dashboard;

/// <summary>
/// Thread-safe, bounded, process-local in-memory log for background services (backfill,
/// poller, etc.). Services write entries; the console status view and the web Status page
/// read them. Each entry gets a sequence number that increases monotonically for the
/// lifetime of this log, so readers can fetch only entries they have not seen.
/// </summary>
public sealed class ServiceLog
{
    public const int MaxEntries = 500;

    private readonly Lock _lock = new();
    private readonly Queue<ServiceLogEntry> _entries = new();
    private readonly TimeProvider _timeProvider;
    private long _latestSequence;

    public ServiceLog()
        : this(TimeProvider.System, Guid.NewGuid().ToString("N"))
    {
    }

    /// <summary>
    /// Lets tests control timestamps, the local time zone and the instance id.
    /// </summary>
    internal ServiceLog(TimeProvider timeProvider, string instanceId)
    {
        _timeProvider = timeProvider;
        InstanceId = instanceId;
    }

    /// <summary>
    /// Identifies this log instance. A reader that sees a different id knows the process (and
    /// its sequence numbering) restarted.
    /// </summary>
    public string InstanceId { get; }

    /// <summary>
    /// The time zone used to show entry timestamps as server local time.
    /// </summary>
    public TimeZoneInfo LocalTimeZone => _timeProvider.LocalTimeZone;

    /// <summary>
    /// Raised when a new entry is added. The event fires on the writer's thread.
    /// </summary>
    public event Action? EntryAdded;

    public void Log(string service, string message, ServiceLogLevel level = ServiceLogLevel.Info)
    {
        lock (_lock)
        {
            _latestSequence++;
            _entries.Enqueue(new ServiceLogEntry(_timeProvider.GetUtcNow().UtcDateTime, service, message, level) { Sequence = _latestSequence });

            while (_entries.Count > MaxEntries)
            {
                _entries.Dequeue();
            }
        }

        EntryAdded?.Invoke();
    }

    public void Info(string service, string message) => Log(service, message, ServiceLogLevel.Info);
    public void Success(string service, string message) => Log(service, message, ServiceLogLevel.Success);
    public void Warning(string service, string message) => Log(service, message, ServiceLogLevel.Warning);
    public void Error(string service, string message) => Log(service, message, ServiceLogLevel.Error);

    /// <summary>
    /// Returns a snapshot of recent entries (newest last).
    /// </summary>
    public List<ServiceLogEntry> GetRecent(int count = 50)
    {
        lock (_lock)
        {
            return _entries.TakeLast(count).ToList();
        }
    }

    /// <summary>
    /// Returns the retained entries whose sequence is greater than <paramref name="after"/>
    /// (oldest first), plus the oldest retained and latest assigned sequence numbers taken
    /// atomically with them. Entries evicted from the bounded history are not returned.
    /// </summary>
    public ServiceLogSnapshot GetEntriesAfter(long after)
    {
        lock (_lock)
        {
            var oldest = _entries.Count == 0 ? 0 : _entries.Peek().Sequence;
            return new ServiceLogSnapshot(
                InstanceId,
                oldest,
                _latestSequence,
                _entries.Where(e => e.Sequence > after).ToList());
        }
    }
}

public enum ServiceLogLevel { Info, Success, Warning, Error }

public record ServiceLogEntry(DateTime Timestamp, string Service, string Message, ServiceLogLevel Level)
{
    /// <summary>
    /// Position of this entry in its <see cref="ServiceLog"/>, starting at 1.
    /// </summary>
    public long Sequence { get; init; }

    /// <summary>
    /// Warnings and errors: the console's "errors only" grouping.
    /// </summary>
    public bool IsProblem => Level is ServiceLogLevel.Warning or ServiceLogLevel.Error;
}

/// <summary>
/// A consistent read of a <see cref="ServiceLog"/>. <see cref="OldestSequence"/> is 0 when no
/// entries are retained; <see cref="LatestSequence"/> is 0 before the first entry.
/// </summary>
public sealed record ServiceLogSnapshot(string InstanceId, long OldestSequence, long LatestSequence, IReadOnlyList<ServiceLogEntry> Entries);
