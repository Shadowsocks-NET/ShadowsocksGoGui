using System.Reflection;
using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class VersionTests
{
    // Regression: VersionPattern used to be declared after CurrentVersion, so the regex was
    // still null while CurrentVersion initialized, ReadCurrentVersion swallowed the
    // NullReferenceException and the GUI reported its own version as 0.0.0.
    [Fact]
    public void CurrentVersion_ComesFromTheAssemblyInformationalVersion()
    {
        var info = typeof(AppUpdateService).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var expected = AppUpdateService.ParseVersion(info);

        Assert.NotNull(expected);
        Assert.NotEqual(0, expected!.Major);
        Assert.Equal($"{expected.Major}.{expected.Minor}.{expected.Build}", AppUpdateService.CurrentVersionText);
    }
    // Regression: the updater used to compare versions with string.Contains, which announced a
    // downgrade from 1.10.0 to 1.1.0 and hid real updates in other combinations.
    [Theory]
    [InlineData("v1.1.0", "v1.10.0", false)]
    [InlineData("v1.15.0", "v1.9.0", true)]
    [InlineData("v1.3.1", "v1.3.0", true)]
    [InlineData("v1.3.0", "v1.3.0", false)]
    [InlineData("v1.3.0-beta.1", "v1.3.0", false)]
    [InlineData("shadowsocks-go v1.15.2", "v1.15.1", true)]
    [InlineData("latest", "v1.3.0", false)]
    public void IsNewer_ComparesNumerically(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, AppUpdateService.IsNewer(candidate, current));
    }

    [Theory]
    [InlineData("v1.3.0", 1, 3, 0)]
    [InlineData("shadowsocks-go v1.15.2", 1, 15, 2)]
    [InlineData("1.2", 1, 2, 0)]
    [InlineData("release-2.0.1-rc1", 2, 0, 1)]
    public void ParseVersion_ExtractsDottedVersion(string text, int major, int minor, int build)
    {
        var version = AppUpdateService.ParseVersion(text);

        Assert.NotNull(version);
        Assert.Equal(major, version!.Major);
        Assert.Equal(minor, version.Minor);
        Assert.Equal(build, version.Build);
    }

    [Fact]
    public void ParseVersion_ReturnsNullWithoutNumbers()
    {
        Assert.Null(AppUpdateService.ParseVersion(""));
        Assert.Null(AppUpdateService.ParseVersion("nightly"));
    }
}
