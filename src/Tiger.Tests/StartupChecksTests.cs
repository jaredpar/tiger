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

    [Theory]
    [InlineData("serve", true)]
    [InlineData("serve --port 6000", true)]
    [InlineData("", false)]
    [InlineData("poll start", false)]
    [InlineData("status", false)]
    [InlineData("--help", false)]
    public void IsHeadless_OnlyForServeCommand(string args, bool expected)
    {
        Assert.Equal(expected, StartupChecks.IsHeadless(args.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
    }

    [Fact]
    public void CheckConfiguration_HeadlessInvalidJson_ExitsWithoutPromptingOrChangingFile()
    {
        var configPath = Path.Combine(_dataDir, "config.json");
        File.WriteAllText(configPath, "{ invalid");
        var console = CreateConsole();

        var exitCode = StartupChecks.CheckConfiguration(console, _dataDir, headless: true);

        Assert.Equal(1, exitCode);
        Assert.Equal($"""
            Error: Invalid JSON in config file {configPath}.
            'i' is an invalid start of a property name. Expected a '"'. Path: $ | LineNumber: 0 | BytePositionInLine: 2.
            Fix the file and start tiger serve again. The default configuration is not used.
            """.ReplaceLineEndings("\n"), console.Output.ReplaceLineEndings("\n").Trim());
        Assert.Equal("{ invalid", File.ReadAllText(configPath));
    }

    [Fact]
    public void CheckConfiguration_InteractiveInvalidJson_StillPromptsForDefaults()
    {
        File.WriteAllText(Path.Combine(_dataDir, "config.json"), "{ invalid");
        var console = CreateConsole().Interactive();
        console.Input.PushTextWithEnter("n");

        var exitCode = StartupChecks.CheckConfiguration(console, _dataDir, headless: false);

        Assert.Equal(1, exitCode);
        Assert.Equal($"""
            Error: Invalid JSON in config file {Path.Combine(_dataDir, "config.json")}.
            'i' is an invalid start of a property name. Expected a '"'. Path: $ | LineNumber: 0 | BytePositionInLine: 2.
            Continue launching Tiger with the default configuration? [y/n] (n): n
            """.ReplaceLineEndings("\n"), console.Output.ReplaceLineEndings("\n").Trim());
    }

    [Fact]
    public void CheckDatabaseSchema_HeadlessOutdated_ExitsWithoutDeletingData()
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

        var exitCode = StartupChecks.CheckDatabaseSchema(console, _dataDir, headless: true);

        Assert.Equal(1, exitCode);
        Assert.Equal($"""
            Error: Database schema is outdated (v{outdatedVersion} → v{TigerDatabase.CurrentSchemaVersion}): {dbPath}.
            tiger serve does not delete data. Run tiger interactively to rebuild the database, then start tiger serve again.
            """.ReplaceLineEndings("\n"), console.Output.ReplaceLineEndings("\n").Trim());
        Assert.Equal(before, HashFiles(dbPath, healthFile, analysisFile));
        Assert.Equal(outdatedVersion, TigerDatabase.GetExistingSchemaVersion(dbPath));
    }

    [Fact]
    public void CheckDatabaseSchema_CurrentOrMissingDatabase_Continues()
    {
        var console = CreateConsole();

        Assert.Null(StartupChecks.CheckDatabaseSchema(console, _dataDir, headless: true));
        Assert.Equal("", console.Output);
    }

    private static string HashFiles(params string[] paths) =>
        string.Join("\n", paths.Select(p => $"{Path.GetFileName(p)} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))}"));
}
