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
}