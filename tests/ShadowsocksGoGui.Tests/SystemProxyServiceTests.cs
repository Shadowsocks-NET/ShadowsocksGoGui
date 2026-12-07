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
    public void ResolveEndpoint_FallsBackToSocksWhenNoHttpListenerExists()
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

        Assert.NotNull(endpoint);
        Assert.Equal("socks=127.0.0.1:1080", endpoint.Value);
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
}
