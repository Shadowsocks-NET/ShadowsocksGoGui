using System.Text;
using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class SubscriptionTests
{
    [Fact]
    public void SsUri_RoundTrips()
    {
        var node = new SubscriptionNode
        {
            Name = "节点 1",
            Method = "aes-128-gcm",
            Server = "example.com",
            Port = 8388,
            Password = "p@ss:word",
        };

        var uri = SubscriptionService.BuildSsUri(node);
        var parsed = SubscriptionService.ParseSsUri(uri);

        Assert.NotNull(parsed);
        Assert.Equal("aes-128-gcm", parsed!.Method);
        Assert.Equal("example.com", parsed.Server);
        Assert.Equal(8388, parsed.Port);
        Assert.Equal("p@ss:word", parsed.Password);
    }

    [Fact]
    public void LegacySsUri_IsParsed()
    {
        var body = Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-128-gcm:password@example.com:8388"));

        var node = SubscriptionService.ParseSsUri("ss://" + body);

        Assert.NotNull(node);
        Assert.Equal("aes-128-gcm", node!.Method);
        Assert.Equal("example.com", node.Server);
        Assert.Equal(8388, node.Port);
    }

    [Fact]
    public void SsUri_RejectsGarbage()
    {
        Assert.Null(SubscriptionService.ParseSsUri("ss://"));
        Assert.Null(SubscriptionService.ParseSsUri("http://example.com"));
        Assert.Null(SubscriptionService.ParseSsUri("ss://not-base64@example.com:not-a-port"));
    }

    [Theory]
    [InlineData("example.com:8388/")]
    [InlineData("[::1]:8388/")]
    public void Sip002_TrailingSlash_IsParsed(string hostPort)
    {
        var uri = "ss://" + UserInfo() + "@" + hostPort;

        var node = SubscriptionService.ParseSsUri(uri);

        Assert.NotNull(node);
        Assert.Equal(8388, node!.Port);
        Assert.True(node.Supported);
    }

    [Fact]
    public void Sip002_PluginQuery_IsMarkedUnsupported()
    {
        var uri = "ss://" + UserInfo() + "@example.com:8388/?plugin=obfs-local";

        var node = SubscriptionService.ParseSsUri(uri);

        Assert.NotNull(node);
        Assert.Equal("example.com", node!.Server);
        Assert.Equal(8388, node.Port);
        Assert.False(node.Supported);
        Assert.Contains("Plugin", node.Note);
    }

    private static string UserInfo() =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes("2022-blake3-aes-128-gcm:AAECAwQFBgcICQoLDA0ODw=="))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');


    [Fact]
    public void ParseSubscription_SkipsUnsupportedProtocols()
    {
        var ss = SubscriptionService.BuildSsUri(new SubscriptionNode
        {
            Method = "aes-128-gcm",
            Server = "example.com",
            Port = 8388,
            Password = "password",
        });

        var payload = string.Join('\n', ss, "vmess://eyJ2IjoiMiJ9",
            "trojan://secret@example.com:443#node-b");

        var (nodes, skipped, error) = SubscriptionService.ParseSubscription(payload);

        Assert.Null(error);
        Assert.Equal(2, skipped);
        var node = Assert.Single(nodes);
        Assert.Equal("aes-128-gcm", node.Method);
    }
}
