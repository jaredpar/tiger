using Spectre.Console.Testing;
using Xunit;

namespace Tiger.Tests;

public class TigerOwnershipLockTests : IDisposable
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), $"tiger-lock-test-{Guid.NewGuid()}");
    private static readonly TigerOwnerInfo s_serveOwner =
        new(1234, TigerOwnerInfo.ServeMode, "http://127.0.0.1:5199", DateTimeOffset.Parse("2026-11-19T19:14:34Z"));

    private string OwnerPath => Path.Combine(_dataDir, TigerOwnershipLock.OwnerFileName);

    public void Dispose()
    {
        Directory.Delete(_dataDir, recursive: true);
    }

    [Fact]
    public void TryAcquire_WritesSidecarAndRejectsSecondOwnerWithMetadataMessage()
    {
        Assert.True(TigerOwnershipLock.TryAcquire(_dataDir, s_serveOwner, out var first, out var firstError));
        using (first)
        {
            Assert.Null(firstError);
            Assert.Equal("""
                {
                  "pid": 1234,
                  "mode": "serve",
                  "url": "http://127.0.0.1:5199",
                  "startedAt": "2026-11-19T19:14:34+00:00"
                }
                """.ReplaceLineEndings("\n"), File.ReadAllText(OwnerPath).ReplaceLineEndings("\n"));

            var acquired = TigerOwnershipLock.TryAcquire(
                _dataDir, TigerOwnerInfo.ForCurrentProcess(TigerOwnerInfo.DashboardMode), out var second, out var secondError);

            Assert.False(acquired);
            Assert.Null(second);
            Assert.Equal(
                $"Tiger serve (PID 1234, http://127.0.0.1:5199) already owns {_dataDir}. Stop it before starting dashboard or running dashboard reset.",
                secondError);
        }
    }

    [Fact]
    public void ReadOwner_AllowsConcurrentWriter_AndUrlUpdatesPreserveOwnerIdentity()
    {
        Assert.True(TigerOwnershipLock.TryAcquire(_dataDir, s_serveOwner, out var ownership, out _));
        using (ownership)
        {
            using (var writer = new FileStream(OwnerPath, FileMode.Open, FileAccess.ReadWrite,
                FileShare.ReadWrite | FileShare.Delete))
            {
                Assert.Equal(s_serveOwner, TigerOwnershipLock.ReadOwner(_dataDir));
            }
            ownership!.UpdateUrl("http://127.0.0.1:5301");
            Assert.Equal(s_serveOwner with { Url = "http://127.0.0.1:5301" }, TigerOwnershipLock.ReadOwner(_dataDir));
            Assert.Equal(s_serveOwner with { Url = "http://127.0.0.1:5301" }, ownership.Owner);
        }
    }

    [Fact]
    public void Dispose_RemovesSidecarAndReleasesLockForReacquire()
    {
        Assert.True(TigerOwnershipLock.TryAcquire(_dataDir, s_serveOwner, out var first, out _));
        first!.Dispose();

        Assert.False(File.Exists(OwnerPath));
        var pollOwner = new TigerOwnerInfo(42, TigerOwnerInfo.PollMode, null, DateTimeOffset.Parse("2026-11-19T20:00:00Z"));
        Assert.True(TigerOwnershipLock.TryAcquire(_dataDir, pollOwner, out var second, out var error));
        using (second)
        {
            Assert.Null(error);
            Assert.False(TigerOwnershipLock.TryAcquire(_dataDir, s_serveOwner, out _, out var conflict));
            Assert.Equal(
                $"Tiger poll (PID 42) already owns {_dataDir}. Stop it before starting dashboard or running dashboard reset.",
                conflict);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{ not json")]
    [InlineData("{}")]
    public void TryAcquire_MissingOrCorruptSidecar_StillReportsConflict(string? sidecar)
    {
        Directory.CreateDirectory(_dataDir);
        if (sidecar is not null)
        {
            File.WriteAllText(OwnerPath, sidecar);
        }

        // Simulates an owner that holds the lock but never wrote valid metadata.
        using var held = new FileStream(
            Path.Combine(_dataDir, TigerOwnershipLock.LockFileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        Assert.False(TigerOwnershipLock.TryAcquire(_dataDir, s_serveOwner, out var ownershipLock, out var error));
        Assert.Null(ownershipLock);
        Assert.Equal(
            $"Another Tiger process already owns {_dataDir} (owner details unavailable). Stop it before starting dashboard or running dashboard reset.",
            error);
    }

    [Fact]
    public void AcquireOrReport_PrintsConflictAsError()
    {
        using var first = TigerOwnershipLock.AcquireOrReport(new TestConsole(), _dataDir, s_serveOwner);
        var console = new TestConsole().Width(400);

        var second = TigerOwnershipLock.AcquireOrReport(console, _dataDir, s_serveOwner);

        Assert.Null(second);
        Assert.Equal(
            $"Error: Tiger serve (PID 1234, http://127.0.0.1:5199) already owns {_dataDir}. Stop it before starting dashboard or running dashboard reset.",
            console.Output.Trim());
    }
}
