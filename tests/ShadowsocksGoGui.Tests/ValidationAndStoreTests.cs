using System;
using System.IO;
using System.Linq;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Models;
using ShadowsocksGoGui.Services;
using ShadowsocksGoGui.Ui;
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

    [Fact]
    public void AppHost_RenameProfile_UpdatesRunningProfileName()
    {
        var root = Path.Combine(Path.GetTempPath(), "ssgui-rename-running-" + Guid.NewGuid().ToString("N"));
        AppPaths.UseDataRootForTests(root);
        try
        {
            var created = ProfileStore.Create("alpha", ProfileTemplate.Socks5Proxy);
            AppHost.SelectProfile(created, force: true, saveCurrent: false);
            AppHost.RecordRunningConfigSnapshot(created, AppHost.CurrentConfig);

            var renamed = AppHost.RenameProfile(created, "beta");

            Assert.Equal("beta", renamed);
            Assert.Equal("beta", AppHost.CurrentProfileName);
            Assert.Equal("beta", AppHost.RunningProfileName);
        }
        finally
        {
            AppHost.ClearRestartNeeded();
            AppHost.SelectProfile(null, force: true, saveCurrent: false);
            AppPaths.UseDataRootForTests(null);
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void FormBuilder_AutoDeclareRuleSet_DeclaresDomainAndPrefixSetsOnce()
    {
        var root = Path.Combine(Path.GetTempPath(), "ssgui-ruleset-autodeclare-" + Guid.NewGuid().ToString("N"));
        AppPaths.UseDataRootForTests(root);
        try
        {
            var domain = RuleSetService.CreateEmpty("domain", "my-domains");
            var prefix = RuleSetService.CreateEmpty("prefix", "my-prefixes");
            var cfg = new ConfigFile();

            Assert.True(FormBuilder.AutoDeclareRuleSet(cfg, "domain", domain.Name));
            Assert.False(FormBuilder.AutoDeclareRuleSet(cfg, "domain", domain.Name));
            Assert.True(FormBuilder.AutoDeclareRuleSet(cfg, "prefix", prefix.Name));
            Assert.False(FormBuilder.AutoDeclareRuleSet(cfg, "prefix", prefix.Name));

            var d = Assert.Single(cfg.Router.DomainSets);
            Assert.Equal(domain.Name, d.Name);
            Assert.Equal(domain.Path, d.Path);

            var p = Assert.Single(cfg.Router.PrefixSets);
            Assert.Equal(prefix.Name, p.Name);
            Assert.Equal(prefix.Path, p.Path);
        }
        finally
        {
            AppPaths.UseDataRootForTests(null);
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void FormBuilder_ItemSubtitle_FallsBackAcrossListenerAndClientAddresses()
    {
        var udpServer = new ServerConfig
        {
            Protocol = "socks5",
            UdpListeners = { new UdpListenerConfig { Address = "127.0.0.1:1080" } },
        };
        Assert.Equal("socks5 · 127.0.0.1:1080", FormBuilder.ItemSubtitle(udpServer));

        var unixServer = new ServerConfig
        {
            Protocol = "http",
            UnixListeners = { new UnixListenerConfig { Address = "/tmp/ss.sock" } },
        };
        Assert.Equal("http · /tmp/ss.sock", FormBuilder.ItemSubtitle(unixServer));

        var splitClient = new ClientConfig
        {
            Protocol = PskUtil.Aes128,
            TcpAddress = "1.2.3.4:443",
        };
        Assert.Equal($"{PskUtil.Aes128} · 1.2.3.4:443", FormBuilder.ItemSubtitle(splitClient));
    }

    [Fact]
    public void Schema_RoutePrefixSetFields_UseLibraryPrefixSetsAndDialogKeysExist()
    {
        var routeFields = Schema.Route.Groups.SelectMany(g => g.Fields).ToDictionary(f => f.Prop);
        Assert.Equal("libraryDomainSets", routeFields["toDomainSets"].OptionsSource);
        Assert.Equal("libraryPrefixSets", routeFields["fromPrefixSets"].OptionsSource);
        Assert.Equal("libraryPrefixSets", routeFields["toPrefixSets"].OptionsSource);
        Assert.Equal("libraryPrefixSets", routeFields["toMatchedDomainExpectedPrefixSets"].OptionsSource);

        foreach (var key in new[] { "profiles.applyRaw", "dialog.nameRequired", "dialog.urlRequired" })
        {
            Assert.True(Strings.Ui.TryGetValue(key, out var tr), $"Missing localization key: {key}");
            Assert.False(string.IsNullOrWhiteSpace(tr.Zh));
            Assert.False(string.IsNullOrWhiteSpace(tr.En));
        }

        Assert.Equal(FieldKind.Mtu, Schema.Server.Groups.SelectMany(g => g.Fields).Single(f => f.Prop == "mtu").Kind);
        Assert.Equal(FieldKind.Mtu, Schema.Client.Groups.SelectMany(g => g.Fields).Single(f => f.Prop == "mtu").Kind);
        Assert.Equal(1492, new ServerConfig().Mtu);
        Assert.Equal(1492, new ClientConfig().Mtu);
        Assert.True(Strings.Fields.TryGetValue("choice.mtu.custom", out var customTr));
        Assert.False(string.IsNullOrWhiteSpace(customTr.Zh));
        Assert.False(string.IsNullOrWhiteSpace(customTr.En));
        foreach (var preset in FormBuilder.MtuPresets)
        {
            var key = $"choice.mtu.{preset}";
            Assert.True(Strings.Fields.TryGetValue(key, out var tr), $"Missing MTU preset key: {key}");
            Assert.False(string.IsNullOrWhiteSpace(tr.Zh));
            Assert.False(string.IsNullOrWhiteSpace(tr.En));
        }
    }

    [Fact]
    public void HostPort_ParsesLoopbackWildcardAndStrictEndpoints()
    {
        HostPort.Split(":8080", out var h1, out var p1);
        Assert.True(HostPort.IsWildcardHost(h1));
        Assert.Equal("8080", p1.ToString());

        HostPort.Split("[::1]:1080", out var h2, out var p2);
        Assert.Equal("[::1]", h2.ToString());
        Assert.Equal("1080", p2.ToString());

        Assert.True(HostPort.TryParseStrict("[2001:db8::1]:443", requireValidIpv6: true, out var v6Host, out var v6Port));
        Assert.Equal("2001:db8::1", v6Host.ToString());
        Assert.Equal(443, v6Port);

        Assert.False(HostPort.TryParseStrict("[not-ipv6]:443", requireValidIpv6: true, out _, out _));
        Assert.False(HostPort.TryParseStrict("bad host:443", requireValidIpv6: false, out _, out _));
        Assert.False(HostPort.TryParseStrict("example.com:70000", requireValidIpv6: false, out _, out _));

        Assert.True(HostPort.IsLoopbackListener("127.0.0.1:8081"));
        Assert.True(HostPort.IsLoopbackListener("[::1]:8081"));
        Assert.True(HostPort.IsLoopbackListener("localhost:8081"));
        Assert.False(HostPort.IsLoopbackListener(":8081"));
        Assert.False(HostPort.IsLoopbackListener("0.0.0.0:8081"));
    }

    [Fact]
    public void PskUtil_DecodedLength_HandlesLongAndMalformedInputs()
    {
        Assert.Equal(0, PskUtil.DecodedLength(""));
        Assert.Equal(0, PskUtil.DecodedLength(null));
        Assert.Equal(-1, PskUtil.DecodedLength("abc"));
        Assert.Equal(-1, PskUtil.DecodedLength("!!!!"));
        Assert.Equal(16, PskUtil.DecodedLength(PskUtil.Generate(PskUtil.Aes128)));
        Assert.Equal(32, PskUtil.DecodedLength(PskUtil.Generate(PskUtil.Aes256)));

        // Exceeds stackalloc fast-path (>256 chars) and exercises ArrayPool path.
        var bigBytes = new byte[300];
        var bigBase64 = Convert.ToBase64String(bigBytes);
        Assert.Equal(300, PskUtil.DecodedLength(bigBase64));
    }

    [Fact]
    public void CfgMetadata_CoversEverySchemaFieldAndObjectContainment()
    {
        foreach (var (type, spec) in Schema.ByType)
        {
            var meta = CfgMetadata.TryGet(type);
            Assert.NotNull(meta);
            foreach (var group in spec.Groups)
            {
                foreach (var field in group.Fields)
                {
                    Assert.True(meta.FindField(field.Prop) is not null,
                        $"Missing CfgMetadata descriptor for {type.Name}.{field.Prop}");
                }
            }
        }

        var cfg = new ConfigFile();
        var route = new RouteConfig { Name = "r1", Client = "direct" };
        route.ToPorts.Add(443);
        cfg.Router.Routes.Add(route);
        Assert.True(cfg.Contains(route));
        Assert.True(cfg.Contains(route.ToPorts));
        Assert.True(cfg.Contains(cfg.Router));
        Assert.False(cfg.Contains(new RouteConfig()));
    }
}
