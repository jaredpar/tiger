using Microsoft.Data.Sqlite;
using Spectre.Console.Testing;
using System.Security.Cryptography;
using Xunit;

namespace Tiger.Tests;

public class StartupChecksTests : IDisposable
{
    private readonly string _dataDir;

    public StartupChecksTests()
    {
        _dataDir = Path.Combine(Path.GetTempPath(), $"tiger-startup-test-{Guid.NewGuid()}");
        Directory.CreateDirectory(_dataDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dataDir, recursive: true);
    }

    private static TestConsole CreateConsole() => new TestConsole().Width(500);

    [Fact]
    public void CheckConfiguration_InvalidJson_ExitsWithoutPromptingOrChangingFile()
    {
        var configPath = Path.Combine(_dataDir, "config.json");
        File.WriteAllText(configPath, "{ invalid");
        var console = CreateConsole();

        var exitCode = StartupChecks.CheckConfiguration(console, _dataDir);

        Assert.Equal(1, exitCode);
        Assert.Equal($"""
            Error: Could not load config file {configPath}.
            'i' is an invalid start of a property name. Expected a '"'. Path: $ | LineNumber: 0 | BytePositionInLine: 2.
            Fix the file and start dashboard again. The default configuration is not used.
            """.ReplaceLineEndings("\n"), console.Output.ReplaceLineEndings("\n").Trim());
        Assert.Equal("{ invalid", File.ReadAllText(configPath));
    }

    [Fact]
    public void CheckDatabaseSchema_Outdated_ExitsWithoutDeletingData()
    {
        var dbPath = Path.Combine(_dataDir, "tiger.db");
        var outdatedVersion = TigerDatabase.CurrentSchemaVersion - 1;
        using (var connection = new SqliteConnection($"Data Source={dbPath}"))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"CREATE TABLE builds (build_id INTEGER); INSERT INTO builds VALUES (7); PRAGMA user_version = {outdatedVersion};";
            cmd.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        var healthFile = Path.Combine(_dataDir, TigerUtils.HealthDirectoryName, "repo", "state.md");
        var analysisFile = Path.Combine(_dataDir, TigerUtils.AnalysisLogsDirectoryName, "run.log");
        Directory.CreateDirectory(Path.GetDirectoryName(healthFile)!);
        Directory.CreateDirectory(Path.GetDirectoryName(analysisFile)!);
        File.WriteAllText(healthFile, "# health");
        File.WriteAllText(analysisFile, "analysis");
        var before = HashFiles(dbPath, healthFile, analysisFile);
        var console = CreateConsole();

        var exitCode = StartupChecks.CheckDatabaseSchema(console, _dataDir);

        Assert.Equal(1, exitCode);
        Assert.Equal($"""
            Error: Database schema is outdated (v{outdatedVersion} → v{TigerDatabase.CurrentSchemaVersion}): {dbPath}.
            Back up the database, then run `dashboard reset` to delete it and its SQLite sidecars. Config, reports and logs are preserved. Start dashboard again to recreate the database.
            """.ReplaceLineEndings("\n"), console.Output.ReplaceLineEndings("\n").Trim());
        Assert.Equal(before, HashFiles(dbPath, healthFile, analysisFile));
        Assert.Equal(outdatedVersion, TigerDatabase.GetExistingSchemaVersion(dbPath));
    }

    [Fact]
    public void CheckDatabaseSchema_CurrentOrMissingDatabase_Continues()
    {
        var console = CreateConsole();

        Assert.Null(StartupChecks.CheckDatabaseSchema(console, _dataDir));
        Assert.Equal("", console.Output);
    }

    private static string HashFiles(params string[] paths) =>
        string.Join("\n", paths.Select(p => $"{Path.GetFileName(p)} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))}"));
}
