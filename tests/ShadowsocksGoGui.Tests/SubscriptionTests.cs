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
}
