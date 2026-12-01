using Xunit;

namespace Tiger.Tests;

public class ServiceLogTests
{
    private static ServiceLog CreateLog() => new(new ManualTimeProvider(), "log-1");

    private static string Describe(ServiceLogSnapshot snapshot) =>
        $"{snapshot.InstanceId} oldest={snapshot.OldestSequence} latest={snapshot.LatestSequence} entries=[{string.Join(", ", snapshot.Entries.Select(e => $"{e.Sequence}:{e.Level}:{e.Service}:{e.Message}"))}]";

    [Fact]
    public void GetEntriesAfter_EmptyLog_ReportsNoSequences()
    {
        Assert.Equal("log-1 oldest=0 latest=0 entries=[]", Describe(CreateLog().GetEntriesAfter(0)));
    }

    [Fact]
    public void Log_AssignsIncreasingSequencesAndReturnsOnlyEntriesAfter()
    {
        var log = CreateLog();
        log.Info("Poller", "one");
        log.Success("Ingestion", "two");
        log.Warning("Analysis", "three");
        log.Error("Health", "four");

        Assert.Equal(
            "log-1 oldest=1 latest=4 entries=[1:Info:Poller:one, 2:Success:Ingestion:two, 3:Warning:Analysis:three, 4:Error:Health:four]",
            Describe(log.GetEntriesAfter(0)));
        Assert.Equal("log-1 oldest=1 latest=4 entries=[3:Warning:Analysis:three, 4:Error:Health:four]", Describe(log.GetEntriesAfter(2)));
        Assert.Equal("log-1 oldest=1 latest=4 entries=[]", Describe(log.GetEntriesAfter(4)));
        Assert.Equal("log-1 oldest=1 latest=4 entries=[]", Describe(log.GetEntriesAfter(99)));
        Assert.Equal("3:three, 4:four", string.Join(", ", log.GetRecent(2).Select(e => $"{e.Sequence}:{e.Message}")));
    }

    [Fact]
    public void Log_EvictsBeyondCapacityAndEntriesAfterSkipsEvicted()
    {
        var log = CreateLog();
        for (var i = 1; i <= ServiceLog.MaxEntries + 3; i++)
        {
            log.Info("Poller", $"m{i}");
        }

        var all = log.GetEntriesAfter(0);
        Assert.Equal("log-1 oldest=4 latest=503 count=500", $"{all.InstanceId} oldest={all.OldestSequence} latest={all.LatestSequence} count={all.Entries.Count}");
        Assert.Equal(Enumerable.Range(4, 500).Select(i => (long)i), all.Entries.Select(e => e.Sequence));
        Assert.Equal(Enumerable.Range(4, 500).Select(i => $"m{i}"), all.Entries.Select(e => e.Message));
        Assert.Equal(Enumerable.Range(4, 500).Select(i => (long)i), log.GetEntriesAfter(1).Entries.Select(e => e.Sequence));
        Assert.Equal("log-1 oldest=4 latest=503 entries=[502:Info:Poller:m502, 503:Info:Poller:m503]", Describe(log.GetEntriesAfter(501)));
        Assert.Equal(Enumerable.Range(4, 500).Select(i => (long)i), log.GetRecent(ServiceLog.MaxEntries).Select(e => e.Sequence));
    }

    [Fact]
    public async Task Log_ConcurrentWritersGetUniqueContiguousSequences()
    {
        var log = CreateLog();
        var added = 0;
        log.EntryAdded += () => Interlocked.Increment(ref added);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(writer => Task.Run(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                log.Info($"Writer{writer}", $"{i}");
            }
        })));

        var snapshot = log.GetEntriesAfter(0);
        Assert.Equal("oldest=301 latest=800 added=800", $"oldest={snapshot.OldestSequence} latest={snapshot.LatestSequence} added={added}");
        Assert.Equal(Enumerable.Range(301, 500).Select(i => (long)i), snapshot.Entries.Select(e => e.Sequence));
    }

    [Fact]
    public void Log_UsesTimeProviderForTimestamps()
    {
        var time = new ManualTimeProvider();
        var log = new ServiceLog(time, "log-1");
        log.Info("Poller", "first");
        time.Advance(TimeSpan.FromSeconds(90));
        log.Info("Poller", "second");

        Assert.Equal(
            "2026-11-19T21:17:10.0000000Z Utc, 2026-11-19T21:18:40.0000000Z Utc",
            string.Join(", ", log.GetRecent().Select(e => $"{e.Timestamp:O} {e.Timestamp.Kind}")));
    }
}

/// <summary>
/// Deterministic clock for service log timestamps. Local time is a fixed UTC-8 zone so rendered
/// local times do not depend on the machine running the tests.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private static readonly TimeZoneInfo TestZone = TimeZoneInfo.CreateCustomTimeZone("Tiger Test Time", TimeSpan.FromHours(-8), "Tiger Test Time", "Tiger Test Time");
    private DateTimeOffset _now = new(2026, 11, 19, 21, 17, 10, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public override TimeZoneInfo LocalTimeZone => TestZone;

    public void Advance(TimeSpan by) => _now += by;
}
