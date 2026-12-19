using System;
using System.IO;
using System.Linq;
using ShadowsocksGoGui.Models;
using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

[Collection("AppPaths")]
public class ValidationAndStoreTests
{
    [Fact]
    public void Validator_FormatsClientPskBadLengthWithAllFourArguments()
    {
        var cfg = new ConfigFile();
        cfg.Servers.Add(new ServerConfig { Name = "s1", Protocol = "socks5", TcpListeners = { new TcpListenerConfig { Address = "127.0.0.1:1080" } } });
        cfg.Clients.Add(new ClientConfig
        {
            Name = "c1",
            Protocol = PskUtil.Aes256,
            Endpoint = "1.2.3.4:8388",
            EnableTcp = true,
            Psk = "AAECAwQFBgcICQoLDA0ODw==", // 16 bytes instead of 32
        });

        var issues = ConfigValidator.Validate(cfg);
        var issue = Assert.Single(issues, i => i.Key == "v.clientPskBadLength");
        Assert.Contains(PskUtil.Aes256, issue.Message);
        Assert.Contains("32", issue.Message);
        Assert.Contains("16", issue.Message);
    }

    [Fact]
    public void Validator_AllowsDnsResolverToReferenceClientGroup()
    {
        var cfg = new ConfigFile();
        cfg.Servers.Add(new ServerConfig { Name = "s1", Protocol = "socks5", TcpListeners = { new TcpListenerConfig { Address = "127.0.0.1:1080" } } });
        cfg.Clients.Add(new ClientConfig { Name = "direct", Protocol = "direct", EnableTcp = true });
        var group = new ClientGroupConfig { Name = "grp" };
        group.Tcp.Clients.Add("direct");
        cfg.ClientGroups.Add(group);
        cfg.Dns.Add(new ResolverConfig { Name = "dns1", Type = "plain", AddrPort = "1.1.1.1:53", TcpClientName = "grp" });

        var issues = ConfigValidator.Validate(cfg);
        Assert.DoesNotContain(issues, i => i.Key == "v.dnsUnknownClient");
    }

    [Fact]
    public void Validator_DetectsCrossServerDuplicateListenersAndTargetedGeoErrors()
    {
        var cfg = new ConfigFile();
        cfg.Servers.Add(new ServerConfig { Name = "s1", Protocol = "socks5", TcpListeners = { new TcpListenerConfig { Address = "127.0.0.1:1080" } } });
        cfg.Servers.Add(new ServerConfig { Name = "s2", Protocol = "http", TcpListeners = { new TcpListenerConfig { Address = "127.0.0.1:1080" } } });
        cfg.Clients.Add(new ClientConfig { Name = "direct", Protocol = "direct", EnableTcp = true });
        cfg.Dns.Add(new ResolverConfig { Name = "sys", Type = "system" });
        cfg.Router.Routes.Add(new RouteConfig { Name = "plain", Client = "direct", ToDomains = { "example.com" } });
        cfg.Router.Routes.Add(new RouteConfig { Name = "geo", Client = "direct", ToGeoIpCountries = { "CN" } });

        var issues = ConfigValidator.Validate(cfg);

        Assert.Contains(issues, i => i.Key == "v.listenerDuplicate");
        var geoIssue = Assert.Single(issues, i => i.Key == "v.routeGeoNoDb");
        Assert.Equal("geo", geoIssue.Args[0]);
    }

    [Fact]
    public void PskUtil_RejectsWhitespaceInBase64()
    {
        Assert.Equal(-1, PskUtil.DecodedLength("AAECAwQFBgcICQoLDA0ODw== "));
        Assert.Equal(-1, PskUtil.DecodedLength("AAECAwQF BgcICQoLDA0ODw=="));
        Assert.Equal(16, PskUtil.DecodedLength("AAECAwQFBgcICQoLDA0ODw=="));
    }

    [Theory]
    [InlineData("1.2.3.4/24", true)]
    [InlineData("2001:db8::/32", true)]
    [InlineData("1.2.3.4", false)]
    [InlineData("12345/24", false)]
    [InlineData("1.2.3.4/+24", false)]
    public void Validator_IsPrefix_ValidatesStrictCidr(string value, bool expected)
    {
        Assert.Equal(expected, ConfigValidator.IsPrefix(value));
    }

    [Fact]
    public void AppPaths_SanitizeFileName_NeutralizesReservedNamesAndTrailingDots()
    {
        Assert.Equal("_CON", AppPaths.SanitizeFileName("CON"));
        Assert.Equal("_nul.json", AppPaths.SanitizeFileName("nul.json"));
        Assert.Equal("foo", AppPaths.SanitizeFileName("foo . "));
        Assert.True(AppPaths.SanitizeFileName(new string('a', 300)).Length <= 120);
    }

    [Fact]
    public void StatsApiClient_GetBaseUrl_UsesHttpsDefaultPortAndHandlesBareIpv6()
    {
        var api = new ApiConfig
        {
            Enabled = true,
            Listeners =
            {
                new ApiListenerConfig { Address = "" },
                new ApiListenerConfig { Address = "fe80::1", EnableTls = true },
            },
        };

        Assert.Equal("https://[fe80::1]:443", StatsApiClient.GetBaseUrl(api));
    }

    [Fact]
    public void SystemProxyService_RejectsPortlessGarbageAndUnbracketedIpv6()
    {
        Assert.Null(SystemProxyService.SelectProxy(true, "not-a-proxy", null, new Uri("https://example.com/")));
        var cfg = ConfigJson.Parse("""
            {
              "servers": [
                {
                  "name": "http",
                  "protocol": "http",
                  "tcpListeners": [{ "network": "tcp", "address": "fe80::1" }]
                }
              ]
            }
            """);
        Assert.Null(SystemProxyService.ResolveEndpoint(cfg));
    }

    [Fact]
    public void ProfileStore_RenameSameNameAndShadowsocksServerTemplateWorkCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), "ssgui-store-tests-" + Guid.NewGuid().ToString("N"));
        AppPaths.UseDataRootForTests(root);
        try
        {
            var created = ProfileStore.Create("home", ProfileTemplate.ShadowsocksServer);
            Assert.Equal("home", created);

            // ShadowsocksServer template must be valid: ss-2022 server + direct client, no unwanted socks5 server.
            var cfg = ProfileStore.Load(created);
            Assert.Single(cfg.Servers);
            Assert.Equal("ss-2022", cfg.Servers[0].Name);
            Assert.Contains(cfg.Clients, c => c.Name == "direct" && c.Protocol == "direct");
            Assert.DoesNotContain(ConfigValidator.Validate(cfg), i => i.Severity == IssueSeverity.Error);

            // Same-name rename must not create "home (2)".
            Assert.Equal("home", ProfileStore.Rename("home", "home"));
            Assert.Equal("Home", ProfileStore.Rename("home", "Home"));
            Assert.Single(ProfileStore.List());
        }
        finally
        {
            AppPaths.UseDataRootForTests(null);
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
