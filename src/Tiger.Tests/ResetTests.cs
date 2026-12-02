using Microsoft.Data.Sqlite;
using Spectre.Console.Testing;
using Xunit;

namespace Tiger.Tests;

public sealed class ResetTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"tiger-reset-{Guid.NewGuid():N}");

    public ResetTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reset_DeletesOnlyDatabaseAndSidecars_RegardlessOfConfigOrSchema(bool outdated)
    {
        var databasePath = Path.Combine(_directory, "tiger.db");
        using (var db = TigerDatabase.Open(databasePath))
        {
            if (outdated)
            {
                db.WithCommand(cmd =>
                {
                    cmd.CommandText = $"PRAGMA user_version = {TigerDatabase.CurrentSchemaVersion - 1}";
                    cmd.ExecuteNonQuery();
                });
            }
        }
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            File.WriteAllText(databasePath + suffix, "sidecar");
        }
        foreach (var file in new[] { "config.json", "health/state.md", "analysis-logs/run.log", "agent-tasks/task.md", "helix.txt" })
        {
            var path = Path.Combine(_directory, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file == "config.json" ? "{ invalid" : file);
        }
        var console = new TestConsole().Width(500);

        Assert.Equal(0, ResetCommand.Reset(console, _directory));
        Assert.Equal("""
            Database reset. Config, reports and logs preserved. Start dashboard to recreate the database.

            """.ReplaceLineEndings("\n"), console.Output.ReplaceLineEndings("\n"));
        Assert.Equal("""
            agent-tasks/task.md: agent-tasks/task.md
            analysis-logs/run.log: analysis-logs/run.log
            config.json: { invalid
            health/state.md: health/state.md
            helix.txt: helix.txt
            """.ReplaceLineEndings("\n"), Snapshot());
        Assert.Equal(0, ResetCommand.Reset(new TestConsole(), _directory));
        using var recreated = TigerDatabase.Open(databasePath);
        Assert.Equal(TigerDatabase.CurrentSchemaVersion, TigerDatabase.GetExistingSchemaVersion(databasePath));
        Assert.Equal(0L, recreated.WithCommand(cmd =>
        {
            cmd.CommandText = "SELECT COUNT(*) FROM builds";
            return (long)cmd.ExecuteScalar()!;
        }));
    }

    [Fact]
    public void Reset_RefusesActiveOwner_AndLeavesEveryFileUntouched()
    {
        File.WriteAllText(Path.Combine(_directory, "tiger.db"), "database");
        File.WriteAllText(Path.Combine(_directory, "tiger.db-wal"), "wal");
        var owner = TigerOwnerInfo.ForCurrentProcess(TigerOwnerInfo.ServeMode, "http://127.0.0.1:5199");
        Assert.True(TigerOwnershipLock.TryAcquire(_directory, owner, out var ownership, out _));
        using (ownership)
        {
            var before = Snapshot();
            var console = new TestConsole().Width(500);
            Assert.Equal(1, ResetCommand.Reset(console, _directory));
            Assert.Equal($"Error: {TigerOwnershipLock.FormatConflict(_directory, owner)}",
                console.Output.Trim());
            Assert.Equal(before, Snapshot());
        }
    }

    [Fact]
    public void Reset_MissingDatabase_IsSuccessfulAndReleasesOwnership()
    {
        Assert.Equal(0, ResetCommand.Reset(new TestConsole(), _directory));
        Assert.Equal("", Snapshot());
        Assert.True(TigerOwnershipLock.TryAcquire(_directory,
            TigerOwnerInfo.ForCurrentProcess("test"), out var ownership, out _));
        ownership!.Dispose();
    }

    [Fact]
    public void Reset_FilesystemFailure_IsReportedAndDoesNotDeleteOtherArtifacts()
    {
        var databasePath = Path.Combine(_directory, "tiger.db");
        Directory.CreateDirectory(databasePath);
        File.WriteAllText(Path.Combine(_directory, "config.json"), "{}");
        var console = new TestConsole().Width(500);

        Assert.Equal(1, ResetCommand.Reset(console, _directory));
        Assert.Equal($"Error: Could not reset database: Access to the path '{databasePath}' is denied.",
            console.Output.Trim());
        Assert.Equal("config.json: {}", Snapshot());
    }

    private string Snapshot() => string.Join("\n",
        Directory.GetFiles(_directory, "*", SearchOption.AllDirectories)
            .Where(path => Path.GetFileName(path) is not ("tiger.lock" or "tiger.owner.json"))
            .Select(path => (Name: Path.GetRelativePath(_directory, path).Replace('\\', '/'), Content: File.ReadAllText(path)))
            .OrderBy(file => file.Name, StringComparer.Ordinal)
            .Select(file => $"{file.Name}: {file.Content}"));
}
