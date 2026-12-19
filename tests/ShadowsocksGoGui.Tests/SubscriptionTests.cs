using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class SubscriptionTests
{
    private const string ValidPsk = "AAECAwQFBgcICQoLDA0ODw==";

    [Fact]
    public void ParseSubscription_ReadsSip008Json()
    {
        var payload = """
            {
              "servers": [
                {
                  "name": "node-a",
                  "method": "2022-blake3-aes-128-gcm",
                  "server": "example.com",
                  "server_port": 8388,
                  "password": "AAECAwQFBgcICQoLDA0ODw=="
                },
                {
                  "name": "plugin-node",
                  "method": "2022-blake3-aes-128-gcm",
                  "server": "plugin.example.com",
                  "server_port": 8389,
                  "password": "AAECAwQFBgcICQoLDA0ODw==",
                  "plugin": "obfs-local"
                }
              ]
            }
            """;

        var (nodes, skipped, error) = SubscriptionService.ParseSubscription(payload);

        Assert.Null(error);
        Assert.Equal(0, skipped);
        Assert.Equal(2, nodes.Count);
        Assert.True(nodes[0].Supported);
        Assert.Equal("node-a", nodes[0].Name);
        Assert.False(nodes[1].Supported);
        Assert.Contains("Plugin", nodes[1].Note);
    }

    [Fact]
    public void ParseSubscription_ReadsShadowsocksGoClientConfig()
    {
        var payload = """
            {
              "clients": [
                {
                  "name": "node-a",
                  "endpoint": "[2001:db8::1]:20220",
                  "protocol": "2022-blake3-aes-128-gcm",
                  "dialerFwmark": 7,
                  "dialerTrafficClass": 32,
                  "enableTCP": false,
                  "dialerTFO": false,
                  "enableUDP": false,
                  "mtu": 1492,
                  "psk": "qQln3GlVCZi5iJUObJVNCw==",
                  "iPSKs": [ "oE/s2z9Q8EWORAB8B3UCxw==" ],
                  "paddingPolicy": "PadAll"
                },
                {
                  "name": "direct",
                  "protocol": "direct",
                  "enableTCP": true,
                  "dialerTFO": true,
                  "enableUDP": true,
                  "mtu": 1492
                }
              ]
            }
            """;

        var (nodes, skipped, error) = SubscriptionService.ParseSubscription(payload);

        Assert.Null(error);
        Assert.Equal(0, skipped);
        var node = Assert.Single(nodes);
        Assert.Equal("node-a", node.Name);
        Assert.Equal("2001:db8::1", node.Server);
        Assert.Equal(20220, node.Port);
        Assert.True(node.Supported);
        Assert.False(node.EnableTcp);
        Assert.False(node.DialerTfo);
        Assert.False(node.EnableUdp);
        Assert.Equal(1492, node.Mtu);
        Assert.Equal(7, node.DialerFwmark);
        Assert.Equal(32, node.DialerTrafficClass);
        Assert.Equal("PadAll", node.PaddingPolicy);
        Assert.Equal("oE/s2z9Q8EWORAB8B3UCxw==", Assert.Single(node.IdentityPsks));
    }

    [Fact]
    public void ParseSubscription_SkipsInvalidServers()
    {
        var payload = """
            {
              "servers": [
                { "name": "invalid", "method": "", "server": "", "server_port": 0 },
                {
                  "name": "valid",
                  "method": "2022-blake3-aes-128-gcm",
                  "server": "example.com",
                  "server_port": 8388,
                  "password": "AAECAwQFBgcICQoLDA0ODw=="
                }
              ]
            }
            """;

        var (nodes, skipped, error) = SubscriptionService.ParseSubscription(payload);

        Assert.Null(error);
        Assert.Equal(1, skipped);
        var node = Assert.Single(nodes);
        Assert.Equal("valid", node.Name);
        Assert.True(node.Supported);
    }

    [Fact]
    public void ParseSubscription_RejectsNonSip008Payloads()
    {
        var legacy = Convert.ToBase64String(
            System.Text.Encoding.UTF8.GetBytes("2022-blake3-aes-128-gcm:" + ValidPsk + "@example.com:8388"));

        var (nodes, skipped, error) = SubscriptionService.ParseSubscription(legacy);

        Assert.Empty(nodes);
        Assert.Equal(0, skipped);
        Assert.NotNull(error);
    }

    [Fact]
    public void ParseSubscription_RejectsJsonWithoutServers()
    {
        var (nodes, skipped, error) = SubscriptionService.ParseSubscription("{}");

        Assert.Empty(nodes);
        Assert.Equal(0, skipped);
        Assert.NotNull(error);
    }

    [Fact]
    public void ParseSubscription_FullShadowsocksGoConfigPrefersClientsAndOmitzeroBooleans()
    {
        const string payload = """
            {
              "servers": [
                { "name": "socks5", "protocol": "socks5", "tcpListeners": [{ "network": "tcp", "address": "127.0.0.1:1080" }] }
              ],
              "clients": [
                {
                  "name": "tcp-only",
                  "protocol": "2022-blake3-aes-128-gcm",
                  "endpoint": "example.com:8388",
                  "enableTCP": true,
                  "psk": "AAECAwQFBgcICQoLDA0ODw=="
                }
              ]
            }
            """;

        var (nodes, skipped, error) = SubscriptionService.ParseSubscription("\uFEFF  " + payload);

        Assert.Null(error);
        Assert.Equal(0, skipped);
        var node = Assert.Single(nodes);
        Assert.Equal("tcp-only", node.Name);
        Assert.True(node.Supported);
        Assert.True(node.EnableTcp);
        Assert.False(node.EnableUdp);
        Assert.False(node.DialerTfo);
    }

    [Fact]
    public void ParseSubscription_Sip008SplitsMultiUserIdentityPsksAndRejectsInvalidPorts()
    {
        const string payload = """
            {
              "servers": [
                {
                  "name": "multi-user",
                  "method": "2022-blake3-aes-128-gcm",
                  "server": "example.com",
                  "server_port": 8388,
                  "password": "oE/s2z9Q8EWORAB8B3UCxw==:qQln3GlVCZi5iJUObJVNCw=="
                },
                {
                  "name": "bad-port",
                  "method": "2022-blake3-aes-128-gcm",
                  "server": "example.com",
                  "server_port": 70000,
                  "password": "AAECAwQFBgcICQoLDA0ODw=="
                }
              ]
            }
            """;

        var (nodes, skipped, error) = SubscriptionService.ParseSubscription(payload);

        Assert.Null(error);
        Assert.Equal(1, skipped);
        var node = Assert.Single(nodes);
        Assert.True(node.Supported);
        Assert.Equal("qQln3GlVCZi5iJUObJVNCw==", node.Password);
        Assert.Equal("oE/s2z9Q8EWORAB8B3UCxw==", Assert.Single(node.IdentityPsks));
    }
}
