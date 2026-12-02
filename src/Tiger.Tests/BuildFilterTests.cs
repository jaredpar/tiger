using Xunit;

namespace Tiger.Tests;

public class BuildFilterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"tiger-filter-test-{Guid.NewGuid()}");

    public BuildFilterTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Parse_CanonicalExpressionIsStableAndListsIgnoredTerms()
    {
        var filter = BuildFilter.Parse("id:14*  PR:77 Branch:release/* kind:ci bogus result:failed def:*-CI pr:x Repo:dotnet/roslyn!");
        var reparsed = BuildFilter.Parse(filter.ToExpression());

        Assert.Equal("repo:dotnet/roslyn! def:*-CI result:failed kind:ci branch:release/* pr:77 id:14*", filter.ToExpression());
        Assert.Equal("bogus, pr:x", string.Join(", ", filter.IgnoredTerms));
        Assert.Equal(filter.ToExpression(), reparsed.ToExpression());
        Assert.Equal("", string.Join(", ", reparsed.IgnoredTerms));
    }

    [Fact]
    public void Parse_EmptyExpressionIsInactive()
    {
        var filter = BuildFilter.Parse(null);

        Assert.Equal("False  (none)", $"{filter.IsActive} {filter.ToExpression()} {filter}");
    }

    [Fact]
    public void SaveAndLoad_DoesNotPersistIgnoredTerms()
    {
        BuildFilter.Parse("repo:roslyn bogus").Save(_dir);

        var loaded = BuildFilter.Load(_dir);

        Assert.Equal("repo:roslyn", loaded.ToExpression());
        Assert.Equal("", string.Join(", ", loaded.IgnoredTerms));
        Assert.Equal("""
            {
              "RepoPattern": "roslyn",
              "IsActive": true
            }
            """, File.ReadAllText(Path.Combine(_dir, "filter.json")), ignoreLineEndingDifferences: true);
    }
}
