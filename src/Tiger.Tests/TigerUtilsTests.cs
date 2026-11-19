using Xunit;

namespace Tiger.Tests;

public class TigerUtilsTests
{
    [Fact]
    public void ResolveConfigDirectory_DefaultsToDotTigerUnderUserProfile()
    {
        var profile = Path.Combine(Path.GetTempPath(), "profile");

        Assert.Equal(Path.Combine(profile, ".tiger"), TigerUtils.ResolveConfigDirectory(null, profile));
        Assert.Equal(Path.Combine(profile, ".tiger"), TigerUtils.ResolveConfigDirectory("", profile));
        Assert.Equal(Path.Combine(profile, ".tiger"), TigerUtils.ResolveConfigDirectory("   ", profile));
    }

    [Fact]
    public void ResolveConfigDirectory_TigerHomeOverridesWithFullPath()
    {
        var profile = Path.Combine(Path.GetTempPath(), "profile");
        var home = Path.Combine(Path.GetTempPath(), "custom-tiger-home");

        Assert.Equal(home, TigerUtils.ResolveConfigDirectory(home, profile));
        Assert.Equal(Path.GetFullPath("relative-tiger-home"), TigerUtils.ResolveConfigDirectory("relative-tiger-home", profile));
    }

    [Fact]
    public void GetConfigDirectory_UsesAndCreatesTigerHome()
    {
        var home = Path.Combine(Path.GetTempPath(), $"tiger-home-test-{Guid.NewGuid()}", "nested");
        var previous = Environment.GetEnvironmentVariable(TigerUtils.TigerHomeVariable);
        Environment.SetEnvironmentVariable(TigerUtils.TigerHomeVariable, home);
        try
        {
            Assert.Equal(home, TigerUtils.GetConfigDirectory());
            Assert.True(Directory.Exists(home));
        }
        finally
        {
            Environment.SetEnvironmentVariable(TigerUtils.TigerHomeVariable, previous);
            Directory.Delete(Path.GetDirectoryName(home)!, recursive: true);
        }
    }
}
