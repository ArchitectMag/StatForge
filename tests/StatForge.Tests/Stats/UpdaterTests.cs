using StatForge.App.Shell;

namespace StatForge.Tests.Stats;

public class UpdaterTests
{
    [Theory]
    [InlineData("v0.2.0", "0.2.0")]
    [InlineData("0.10.3", "0.10.3")]
    [InlineData("v1.2", "1.2.0")]
    [InlineData("StatForge v2.0.1-beta", "2.0.1")]
    public void ParsesReleaseTags(string tag, string expected) => Assert.Equal(Version.Parse(expected), Updater.ParseVersion(tag));

    [Fact]
    public void RejectsTagsWithoutVersion() => Assert.Null(Updater.ParseVersion("latest"));

    [Fact]
    public void NewerVersionsCompareByNumber() => Assert.True(Updater.ParseVersion("v0.10.0") > Updater.ParseVersion("v0.9.9"));
}
