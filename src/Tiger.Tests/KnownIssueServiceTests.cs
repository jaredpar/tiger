using Xunit;

namespace Tiger.Tests;

public class KnownIssueServiceTests
{
    [Fact]
    public async Task RefreshPass_UsesUpdatedConfigurationWithoutChangingAnActivePass()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"tiger-known-issues-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            using var database = TigerDatabase.Open(Path.Combine(directory, "tiger.db"));
            var config = new TigerConfig
            {
                Sources = [new() { Organization = "org", Project = "project", Repositories = ["owner/old", "owner/shared"] }],
            };
            using var service = new KnownIssueService(config, database);
            var calls = new List<string>();
            await service.RefreshConfiguredRepositoriesAsync((repository, _) =>
            {
                calls.Add(repository);
                config.Sources =
                [
                    new() { Organization = "org", Project = "project", Repositories = ["owner/new", "owner/shared"] },
                    new() { Organization = "other", Project = "project", Repositories = ["owner/shared"] },
                ];
                return Task.CompletedTask;
            }, CancellationToken.None);
            await service.RefreshConfiguredRepositoriesAsync((repository, _) =>
            {
                calls.Add(repository);
                return Task.CompletedTask;
            }, CancellationToken.None);
            config.Sources = [];
            await service.RefreshConfiguredRepositoriesAsync((repository, _) =>
            {
                calls.Add(repository);
                return Task.CompletedTask;
            }, CancellationToken.None);

            Assert.Equal("""
                owner/old
                owner/shared
                owner/new
                owner/shared
                """.ReplaceLineEndings("\n"), string.Join("\n", calls));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }
}
