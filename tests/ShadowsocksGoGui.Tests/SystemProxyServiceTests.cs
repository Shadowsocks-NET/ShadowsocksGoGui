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
}
