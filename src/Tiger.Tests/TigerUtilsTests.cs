using Xunit;

namespace Tiger.Tests;

public class TigerUtilsTests
{
    [Fact]
    public void ResolveConfigDirectory_DefaultsToDotTigerUnderUserProfile()
    {
        var profile = Path.Combine(Path.GetTempPath(), "profile");

        Assert.Equal(Path.Combine(profile, ".tiger"), TigerEnvironment.ResolveConfigDirectory(null, profile));
        Assert.Equal(Path.Combine(profile, ".tiger"), TigerEnvironment.ResolveConfigDirectory("", profile));
        Assert.Equal(Path.Combine(profile, ".tiger"), TigerEnvironment.ResolveConfigDirectory("   ", profile));
    }

    [Fact]
    public void ResolveConfigDirectory_TigerHomeOverridesWithFullPath()
    {
        var profile = Path.Combine(Path.GetTempPath(), "profile");
        var home = Path.Combine(Path.GetTempPath(), "custom-tiger-home");

        Assert.Equal(home, TigerEnvironment.ResolveConfigDirectory(home, profile));
        Assert.Equal(Path.GetFullPath("relative-tiger-home"), TigerEnvironment.ResolveConfigDirectory("relative-tiger-home", profile));
    }

    [Fact]
    public void GetConfigDirectory_UsesAndCreatesTigerHome()
    {
        var home = Path.Combine(Path.GetTempPath(), $"tiger-home-test-{Guid.NewGuid()}", "nested");
        var previous = Environment.GetEnvironmentVariable(TigerEnvironment.TigerHomeVariable);
        Environment.SetEnvironmentVariable(TigerEnvironment.TigerHomeVariable, home);
        try
        {
            Assert.Equal(home, TigerEnvironment.GetConfigDirectory());
            Assert.True(Directory.Exists(home));
        }
        finally
        {
            Environment.SetEnvironmentVariable(TigerEnvironment.TigerHomeVariable, previous);
            Directory.Delete(Path.GetDirectoryName(home)!, recursive: true);
        }
    }
}
