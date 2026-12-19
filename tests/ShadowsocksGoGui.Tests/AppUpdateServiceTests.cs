using System.Collections.Generic;
using System.Runtime.InteropServices;
using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class AppUpdateServiceTests
{
    [Theory]
    [InlineData("https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/tag/v1.5.1", "v1.5.1")]
    [InlineData("https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/tag/v1.5.1/", "v1.5.1")]
    [InlineData("https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/tag/v2.0.0-beta.1?foo=bar", "v2.0.0-beta.1")]
    [InlineData("https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases", null)]
    [InlineData("https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/tag/", null)]
    [InlineData("not a url", null)]
    [InlineData(null, null)]
    public void ParseTagFromReleasePageUrl_ExtractsTag(string? url, string? expected)
    {
        Assert.Equal(expected, AppUpdateService.ParseTagFromReleasePageUrl(url));
    }

    [Fact]
    public void SelectWindowsAsset_DoesNotFallbackFromX64ToArm64()
    {
        var assets = new List<(string Name, string Url, string? Digest, long Size)>
        {
            ("ShadowsocksGoGui-v1.6.0-windows-arm64.tar.zst", "https://github.com/x/y/arm64.tar.zst", null, 100),
        };
        var release = new AppUpdateRelease();

        AppUpdateService.SelectWindowsAsset(release, assets, Architecture.X64);

        Assert.Null(release.AssetName);
        Assert.Null(release.AssetUrl);
    }

    [Fact]
    public void SelectWindowsAsset_AllowsArm64ToFallbackToX64()
    {
        var assets = new List<(string Name, string Url, string? Digest, long Size)>
        {
            ("ShadowsocksGoGui-v1.6.0-windows-x64.tar.zst", "https://github.com/x/y/x64.tar.zst", null, 100),
        };
        var release = new AppUpdateRelease();

        AppUpdateService.SelectWindowsAsset(release, assets, Architecture.Arm64);

        Assert.Equal("ShadowsocksGoGui-v1.6.0-windows-x64.tar.zst", release.AssetName);
    }

    [Fact]
    public void ParseVersion_HandlesOversizedSegmentsWithoutThrowing()
    {
        Assert.Null(AppUpdateService.ParseVersion("v99999999999999999999.1.0"));
    }
}