using System;
using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class SystemProxyServiceTests
{
    [Fact]
    public void ResolveEndpoint_PrefersSimpleHttpEndpointForSettingsCompatibility()
    {
        const string json = """
            {
              "servers": [
                {
                  "name": "http",
                  "protocol": "http",
                  "tcpListeners": [
                    { "network": "tcp", "address": "127.0.0.1:8080" }
                  ]
                },
                {
                  "name": "socks",
                  "protocol": "socks5",
                  "tcpListeners": [
                    { "network": "tcp", "address": "127.0.0.1:1080" }
                  ]
                }
              ]
            }
            """;

        var endpoint = SystemProxyService.ResolveEndpoint(ConfigJson.Parse(json));

        Assert.NotNull(endpoint);
        Assert.Equal("127.0.0.1:8080", endpoint.Value);
        Assert.DoesNotContain("socks=", endpoint.Value);
    }

    [Fact]
    public void ResolveEndpoint_ReturnsNullForSocksOnlyProfile()
    {
        const string json = """
            {
              "servers": [
                {
                  "name": "socks",
                  "protocol": "socks5",
                  "tcpListeners": [
                    { "network": "tcp", "address": "127.0.0.1:1080" }
                  ]
                }
              ]
            }
            """;

        var endpoint = SystemProxyService.ResolveEndpoint(ConfigJson.Parse(json));

        Assert.Null(endpoint);
    }

    [Fact]
    public void ResolveHttpProxyUri_ReturnsHttpListenerAsProxyUri()
    {
        const string json = """
            {
              "servers": [
                {
                  "name": "http",
                  "protocol": "http",
                  "tcpListeners": [
                    { "network": "tcp", "address": "127.0.0.1:8080" }
                  ]
                }
              ]
            }
            """;

        var uri = SystemProxyService.ResolveHttpProxyUri(ConfigJson.Parse(json));

        Assert.Equal(new Uri("http://127.0.0.1:8080"), uri);
    }

    [Fact]
    public void ResolveHttpProxyUri_IsNullWithoutUsableHttpListener()
    {
        const string socksOnly = """
            {
              "servers": [
                {
                  "name": "socks",
                  "protocol": "socks5",
                  "tcpListeners": [
                    { "network": "tcp", "address": "127.0.0.1:1080" }
                  ]
                }
              ]
            }
            """;

        Assert.Null(SystemProxyService.ResolveHttpProxyUri(ConfigJson.Parse(socksOnly)));
        Assert.Null(SystemProxyService.ResolveHttpProxyUri(null));
    }

    [Fact]
    public void SelectProxy_DisabledOrEmpty_ReturnsNull()
    {
        var destination = new Uri("https://api.github.com/");

        Assert.Null(SystemProxyService.SelectProxy(false, "127.0.0.1:8080", null, destination));
        Assert.Null(SystemProxyService.SelectProxy(true, "", null, destination));
        Assert.Null(SystemProxyService.SelectProxy(true, null, null, destination));
    }

    [Fact]
    public void SelectProxy_SingleHostPort_AppliesToHttps()
    {
        var uri = SystemProxyService.SelectProxy(true, "192.168.10.150:8080", null, new Uri("https://api.github.com/"));

        Assert.Equal(new Uri("http://192.168.10.150:8080"), uri);
    }

    [Fact]
    public void SelectProxy_PerProtocolList_PicksTheSchemeEntry()
    {
        const string list = "http=127.0.0.1:8081;https=127.0.0.1:8082;socks=127.0.0.1:1080";

        Assert.Equal(new Uri("http://127.0.0.1:8082"),
            SystemProxyService.SelectProxy(true, list, null, new Uri("https://api.github.com/")));
        Assert.Equal(new Uri("http://127.0.0.1:8081"),
            SystemProxyService.SelectProxy(true, list, null, new Uri("http://example.com/")));
    }

    [Fact]
    public void SelectProxy_PerProtocolListWithoutHttpsEntry_IsDirectForHttps()
    {
        Assert.Null(SystemProxyService.SelectProxy(true, "http=127.0.0.1:8081", null,
            new Uri("https://api.github.com/")));
    }

    [Theory]
    [InlineData("*.github.com", "api.github.com", true)]
    [InlineData("api.github.com", "api.github.com", true)]
    [InlineData("*.example.com;<local>", "intranet", true)]
    [InlineData("<local>", "api.github.com", false)]
    [InlineData("*.example.com", "api.github.com", false)]
    [InlineData(null, "127.0.0.1", true)]
    public void SelectProxy_RespectsProxyOverride(string? bypass, string host, bool expectNull)
    {
        var uri = SystemProxyService.SelectProxy(true, "192.168.10.150:8080", bypass, new Uri($"https://{host}/"));

        if (expectNull)
            Assert.Null(uri);
        else
            Assert.Equal(new Uri("http://192.168.10.150:8080"), uri);
    }
}