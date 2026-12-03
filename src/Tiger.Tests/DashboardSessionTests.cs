using System.Text.Json;
using Microsoft.Data.Sqlite;
using Spectre.Console.Testing;
using Xunit;

namespace Tiger.Tests;

public sealed class DashboardSessionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tiger-sessions-{Guid.NewGuid():N}");

    public DashboardSessionTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    private TigerOwnershipLock Own(DashboardSession session)
    {
        Assert.True(TigerOwnershipLock.TryAcquire(session.DirectoryPath,
            TigerOwnerInfo.ForCurrentProcess(TigerOwnerInfo.DashboardMode), out var ownership, out _));
        return ownership!;
    }

    [Theory]
    [InlineData("")]
    [InlineData("../main")]
    [InlineData(@"..\main")]
    [InlineData(".")]
    [InlineData("-test")]
    [InlineData("has space")]
    [InlineData("a:b")]
    [InlineData("tést")]
    [InlineData("line\n")]
    public void InvalidNames_RejectWithoutCreatingDirectories(string name)
    {
        Assert.False(DashboardSession.IsValidName(name));
        var exception = Assert.Throws<ArgumentException>(() => new DashboardSession(_root, name));
        Assert.Equal("name", exception.ParamName);
        Assert.Equal("", string.Join("\n", Directory.GetFileSystemEntries(_root)));
    }

    [Fact]
    public void Names_ArePortableAndCanonical_AndCookieIdentityIncludesRoot()
    {
        var session = new DashboardSession(_root, "Fix_123-a");
        Assert.Equal("fix_123-a", session.Name);
        Assert.Equal(Path.Combine(_root, "sessions", "fix_123-a"), session.DirectoryPath);
        Assert.Equal(session.CookieName, new DashboardSession(_root, "FIX_123-A").CookieName);
        Assert.NotEqual(session.CookieName, new DashboardSession(_root, "other").CookieName);
        Assert.NotEqual(session.CookieName, new DashboardSession(Path.Combine(_root, "other-root"), "fix_123-a").CookieName);
        Assert.False(DashboardSession.IsValidName(new string('a', 65)));
    }

    [Fact]
    public void Initialize_CopiesOnlyConfigAndCredentialsOnce_AndRemembersPort()
    {
        File.WriteAllText(Path.Combine(_root, "config.json"), """{"sources":[]}""");
        File.WriteAllText(Path.Combine(_root, "helix.txt"), "fixture-token");
        File.WriteAllText(Path.Combine(_root, "tiger.db"), "main database");
        Directory.CreateDirectory(Path.Combine(_root, "health"));
        File.WriteAllText(Path.Combine(_root, "health", "state.md"), "main report");
        var session = new DashboardSession(_root, "test");
        using (Own(session))
        {
            Assert.Equal(0, session.Initialize(0));
            Assert.Equal("""
                config.json
                helix.txt
                session.json
                tiger.lock
                tiger.owner.json
                """.ReplaceLineEndings("\n"),
                string.Join("\n", Directory.GetFiles(session.DirectoryPath).Select(Path.GetFileName).Order(StringComparer.Ordinal)));
            Assert.Equal("""{"sources":[]}""", File.ReadAllText(Path.Combine(session.DirectoryPath, "config.json")));
            Assert.Equal("fixture-token", File.ReadAllText(Path.Combine(session.DirectoryPath, "helix.txt")));
            Assert.Equal("", string.Join("\n", Directory.GetDirectories(session.DirectoryPath)));
            session.RememberPort(5301);
            Assert.Equal("""
                {
                  "version": 1,
                  "port": 5301
                }
                """.ReplaceLineEndings("\n"),
                File.ReadAllText(Path.Combine(session.DirectoryPath, DashboardSession.MetadataFileName)).ReplaceLineEndings("\n"));
        }

        File.WriteAllText(Path.Combine(_root, "config.json"), "{ changed main config");
        File.WriteAllText(Path.Combine(_root, "helix.txt"), "changed-main-token");
        File.WriteAllText(Path.Combine(session.DirectoryPath, "config.json"), """{"backfillDays":5,"sources":[]}""");
        File.Delete(Path.Combine(session.DirectoryPath, "helix.txt"));
        var restarted = new DashboardSession(_root, "TEST");
        using (Own(restarted))
        {
            Assert.Equal(5301, restarted.Initialize(0));
            Assert.Equal(5401, restarted.Initialize(5401));
            Assert.Equal(5301, restarted.Initialize(0));
            Assert.Equal("""{"backfillDays":5,"sources":[]}""",
                File.ReadAllText(Path.Combine(session.DirectoryPath, "config.json")));
            Assert.False(File.Exists(Path.Combine(session.DirectoryPath, "helix.txt")));
            File.Delete(Path.Combine(session.DirectoryPath, "config.json"));
            Assert.Equal(5301, restarted.Initialize(0));
            Assert.False(File.Exists(Path.Combine(session.DirectoryPath, "config.json")));
        }
        Assert.Equal("main database", File.ReadAllText(Path.Combine(_root, "tiger.db")));
        Assert.Equal("main report", File.ReadAllText(Path.Combine(_root, "health", "state.md")));
    }

    [Fact]
    public void Initialize_WithoutMainConfig_PersistsDefaultsWithoutCreatingMainFiles()
    {
        var session = new DashboardSession(_root, "fresh");
        using var ownership = Own(session);
        Assert.Equal(0, session.Initialize(0));
        Assert.Equal("""
            {
              "pollIntervalSeconds": 300,
              "backfillDays": 14,
              "sources": [
                {
                  "organization": "dnceng-public",
                  "project": "public",
                  "repositoryType": "GitHub",
                  "repositories": [
                    "dotnet/roslyn"
                  ]
                }
              ]
            }
            """.ReplaceLineEndings("\n"),
            File.ReadAllText(Path.Combine(session.DirectoryPath, "config.json")).ReplaceLineEndings("\n"));
        Assert.Equal("", string.Join("\n", Directory.GetFiles(_root)));
    }

    [Fact]
    public void Initialize_RecoversIncompleteSeedingWithoutOverwritingSessionEdits()
    {
        var session = new DashboardSession(_root, "partial");
        File.WriteAllText(Path.Combine(_root, "config.json"), "main config");
        File.WriteAllText(Path.Combine(_root, "helix.txt"), "fixture-token");
        using var ownership = Own(session);
        File.WriteAllText(Path.Combine(session.DirectoryPath, "config.json"), "session config");
        File.WriteAllText(Path.Combine(session.DirectoryPath, "session.json.tmp"), "interrupted write");
        Assert.Equal(0, session.Initialize(0));
        Assert.Equal("session config", File.ReadAllText(Path.Combine(session.DirectoryPath, "config.json")));
        Assert.Equal("fixture-token", File.ReadAllText(Path.Combine(session.DirectoryPath, "helix.txt")));
        Assert.False(File.Exists(Path.Combine(session.DirectoryPath, "session.json.tmp")));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{ bad")]
    [InlineData("""{"version":2,"port":5301}""")]
    [InlineData("""{"version":1,"port":0}""")]
    [InlineData("""{"version":1,"port":65536}""")]
    public async Task CorruptMetadata_FailsBeforeRuntime_AndIsNotReplaced(string metadata)
    {
        var session = new DashboardSession(_root, "corrupt");
        Directory.CreateDirectory(session.DirectoryPath);
        var path = Path.Combine(session.DirectoryPath, DashboardSession.MetadataFileName);
        File.WriteAllText(path, metadata);
        var creations = 0;
        var console = new TestConsole().Width(500);
        var result = await ServeHost.RunAsync(console, session.DirectoryPath, 0,
            _ => { creations++; throw new InvalidOperationException("Unexpected runtime"); },
            CancellationToken.None, session: session);
        Assert.Equal(1, result);
        Assert.Equal(0, creations);
        Assert.Equal(metadata, File.ReadAllText(path));
        using var ownership = Own(session);
        Assert.Throws<JsonException>(() => session.Initialize(0));
    }
}
