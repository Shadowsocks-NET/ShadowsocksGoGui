using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ShadowsocksGoGui.Models;
using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class RuleSetTests
{
    // v2ray's "domain:" means "this domain and its subdomains", ss-go's "domain:" means
    // exact match. Mapping them the wrong way round silently turns a block list into a no-op.
    [Fact]
    public void V2rayRules_MapToSsGoSemantics()
    {
        var raw = string.Join('\n',
            "domain:example.com",
            "full:exact.example.com",
            "regex:^ads\\.",
            "keyword:track",
            "||blocked.com^");

        var (text, count) = RuleSetService.NormalizeDomain(raw, "v2ray", "unit", "test");

        Assert.Equal(5, count);
        Assert.Contains("suffix:example.com", text);
        Assert.Contains("domain:exact.example.com", text);
        Assert.Contains("regexp:^ads\\.", text);
        Assert.Contains("keyword:track", text);
        Assert.Contains("suffix:blocked.com", text);
    }

    [Fact]
    public void SsGoRules_KeepExactMatchSemantics()
    {
        var (text, count) = RuleSetService.NormalizeDomain("domain:example.com", "ssgo", "unit", "test");

        Assert.Equal(1, count);
        Assert.Contains("domain:example.com", text);
        Assert.DoesNotContain("suffix:example.com", text);
    }

    [Theory]
    [InlineData("example.com")]
    [InlineData(".example.com")]
    [InlineData("*.example.com")]
    [InlineData("||example.com^")]
    public void BareDomains_BecomeSuffixRules(string line)
    {
        var (text, count) = RuleSetService.NormalizeDomain(line, "auto", "unit", "test");

        Assert.Equal(1, count);
        Assert.Contains("suffix:example.com", text);
    }

    [Fact]
    public void CommentsAndBlankLines_AreIgnored()
    {
        var raw = string.Join('\n', "# comment", "! adblock header", "", "   ", "example.com");

        var (_, count) = RuleSetService.NormalizeDomain(raw, "auto", "unit", "test");

        Assert.Equal(1, count);
    }

    [Fact]
    public void NormalizeDomain_HandlesBomAttributesInlineCommentsAndAdBlockPaths()
    {
        var raw = string.Join('\n',
            "\uFEFF  domain:example.com @cn # inline comment",
            "||ads.example.org/banner.js^$third-party",
            "..sub.example.net");

        var (text, count) = RuleSetService.NormalizeDomain(raw, "v2ray", "unit", "test");

        Assert.Equal(3, count);
        Assert.Contains("suffix:example.com\n", text.Replace("\r\n", "\n"));
        Assert.Contains("suffix:ads.example.org\n", text.Replace("\r\n", "\n"));
        Assert.Contains("suffix:sub.example.net\n", text.Replace("\r\n", "\n"));
    }

    [Fact]
    public void NormalizePrefix_RejectsMalformedAndLegacyShorthandIps()
    {
        var raw = string.Join('\n',
            "\uFEFF  1.2.3.0/24 # ok",
            "1.2.3.4/24/99",
            "12345",
            "2001:db8::/32");

        var (text, count) = RuleSetService.NormalizePrefix(raw, "unit", "test");

        Assert.Equal(2, count);
        Assert.Contains("1.2.3.0/24", text);
        Assert.Contains("2001:db8::/32", text);
        Assert.DoesNotContain("0.0.48.57", text);
    }

    [Fact]
    public void LooksLikeGob_And_IsValidMmdb_ValidateBinaryHeaders()
    {
        byte[] gob = [0x4D, 0x7F, 0x03, 0x01, 0x01, 0x0A, .. Encoding.ASCII.GetBytes("BuilderGob"), 0x01, 0xFF, 0x80];
        Assert.True(RuleSetService.LooksLikeGob(gob));
        Assert.False(RuleSetService.LooksLikeGob(Encoding.UTF8.GetBytes("<!DOCTYPE html><html>BuilderGob</html>")));
        Assert.False(RuleSetService.LooksLikeGob(Encoding.UTF8.GetBytes("domain:example.com\n")));

        byte[] mmdb = [.. new byte[64], 0xAB, 0xCD, 0xEF, .. Encoding.ASCII.GetBytes("MaxMind.com"), 0x00, 0x01];
        Assert.True(RuleSetService.IsValidMmdb(mmdb));
        Assert.False(RuleSetService.IsValidMmdb(Encoding.UTF8.GetBytes("<html>not mmdb</html>")));
    }

    [Theory]
    [InlineData("ss-go-gob-category-ads-all", "category-ads-all")]
    [InlineData("ss-go-gob-geolocation-!cn@cn", "geolocation-!cn@cn")]
    [InlineData("ss-go-cn.txt", "cn")]
    [InlineData("private.txt", "private")]
    public void InferNameFromFileName_StripsPrefixesAndExtensions(string fileName, string expected)
    {
        Assert.Equal(expected, RuleSetService.InferNameFromFileName(fileName));
    }

    [Fact]
    public void NormalizeDomain_PreservesSsGoCapacityHintAndExactSemantics()
    {
        var raw = "# shadowsocks-go domain set capacity hint 1 0 0 0 DSKR\ndomain:example.com\n";
        var (text, count) = RuleSetService.NormalizeDomain(raw, "auto", "unit", "test");

        Assert.Equal(1, count);
        Assert.StartsWith("# shadowsocks-go domain set capacity hint 1 0 0 0 DSKR", text);
        Assert.Contains("domain:example.com", text);
        Assert.DoesNotContain("suffix:example.com", text);
    }

    [Fact]
    public void BuildCandidateUrls_AddsReleasesAndJsDelivrMirrorsForRawGitHub()
    {
        var mmdbUrls = RuleSetService.BuildCandidateUrls(
            "https://raw.githubusercontent.com/Loyalsoldier/geoip/release/Country.mmdb");
        Assert.Equal(
        [
            "https://raw.githubusercontent.com/Loyalsoldier/geoip/release/Country.mmdb",
            "https://github.com/Loyalsoldier/geoip/releases/latest/download/Country.mmdb",
            "https://cdn.jsdelivr.net/gh/Loyalsoldier/geoip@release/Country.mmdb",
        ], mmdbUrls);

        var gobUrls = RuleSetService.BuildCandidateUrls(
            "https://raw.githubusercontent.com/database64128/shadowsocks-go-domain-sets/release/ss-go-gob-cn");
        Assert.Equal(
        [
            "https://raw.githubusercontent.com/database64128/shadowsocks-go-domain-sets/release/ss-go-gob-cn",
            "https://cdn.jsdelivr.net/gh/database64128/shadowsocks-go-domain-sets@release/ss-go-gob-cn",
        ], gobUrls);

        var customUrls = RuleSetService.BuildCandidateUrls("https://example.com/rules.txt");
        Assert.Equal(["https://example.com/rules.txt"], customUrls);
    }
}

[Collection("AppPaths")]
public class RuleSetLibraryTests
{
    [Fact]
    public async Task ImportGobAndGeoIp_AndApplyRecommendedRouting_ProducesValidConfig()
    {
        var root = Path.Combine(Path.GetTempPath(), "ssgui-rulelib-" + Guid.NewGuid().ToString("N"));
        var srcDir = Path.Combine(root, "incoming");
        Directory.CreateDirectory(srcDir);
        AppPaths.UseDataRootForTests(root);
        try
        {
            byte[] fakeGob = [0x4D, 0x7F, 0x03, 0x01, 0x01, 0x0A, .. Encoding.ASCII.GetBytes("BuilderGob"), 0x01, 0xFF, 0x80, 0x00];
            foreach (var fileName in new[]
            {
                "ss-go-gob-category-ads-all",
                "ss-go-gob-private",
                "ss-go-gob-cn",
                "ss-go-gob-geolocation-!cn@cn",
            })
            {
                var p = Path.Combine(srcDir, fileName);
                await File.WriteAllBytesAsync(p, fakeGob);
                var (ok, msg) = await RuleSetService.ImportAsync("domain", fileName, p, "auto");
                Assert.True(ok, msg);
            }

            var cnInfo = RuleSetService.Find("domain", "cn");
            Assert.NotNull(cnInfo);
            Assert.True(cnInfo!.IsGob);
            Assert.Equal("gob", cnInfo.DomainSetType);
            Assert.Equal(fakeGob, await File.ReadAllBytesAsync(cnInfo.Path));
            Assert.Contains("gob", RuleSetService.Preview(cnInfo), StringComparison.OrdinalIgnoreCase);

            var prefixSrc = Path.Combine(srcDir, "private.txt");
            await File.WriteAllTextAsync(prefixSrc, "10.0.0.0/8\n192.168.0.0/16\n");
            var (prefixOk, prefixMsg) = await RuleSetService.ImportAsync("prefix", "private.txt", prefixSrc, "auto");
            Assert.True(prefixOk, prefixMsg);

            var mmdbSrc = Path.Combine(srcDir, "Country.mmdb");
            byte[] fakeMmdb = [.. new byte[64], 0xAB, 0xCD, 0xEF, .. Encoding.ASCII.GetBytes("MaxMind.com"), 0x00, 0x01];
            await File.WriteAllBytesAsync(mmdbSrc, fakeMmdb);
            var (geoOk, geoMsg) = await RuleSetService.ImportGeoIpAsync(mmdbSrc);
            Assert.True(geoOk, geoMsg);
            Assert.True(RuleSetService.GetGeoIp().Exists);

            var cfg = new ConfigFile();
            cfg.Servers.Add(new ServerConfig
            {
                Name = "socks5",
                Protocol = "socks5",
                TcpListeners = { new TcpListenerConfig { Network = "tcp", Address = "127.0.0.1:1080" } },
            });
            cfg.Clients.Add(new ClientConfig
            {
                Name = "proxy",
                Protocol = PskUtil.Aes128,
                Endpoint = "198.51.100.1:20220",
                EnableTcp = true,
                EnableUdp = true,
                Psk = PskUtil.Generate(PskUtil.Aes128),
            });
            cfg.Dns.Add(new ResolverConfig
            {
                Name = "remote-dns",
                Type = "plain",
                AddrPort = "1.1.1.1:53",
                TcpClientName = "proxy",
                UdpClientName = "proxy",
            });
            cfg.Router.DefaultTcpClientName = "proxy";
            cfg.Router.DefaultUdpClientName = "proxy";
            cfg.Router.Routes.Add(new RouteConfig { Name = "custom-keep", Client = "proxy", ToDomains = { "example.org" } });

            var first = RuleSetService.ApplyRecommendedRouting(cfg);
            Assert.Equal(4, first.DomainSetsApplied);
            Assert.Equal(1, first.PrefixSetsApplied);
            Assert.Equal(3, first.RoutesAdded);
            Assert.True(first.GeoIpSet);
            Assert.True(first.DirectClientAdded);
            Assert.True(first.SystemResolverAdded);

            Assert.Equal(AppPaths.GeoIpDbFile, cfg.Router.GeoLite2CountryDbPath);
            Assert.All(cfg.Router.DomainSets, d => Assert.Equal("gob", d.Type));
            Assert.Equal("ads", cfg.Router.Routes[0].Name);
            Assert.Equal("reject", cfg.Router.Routes[0].Client);
            Assert.Equal("direct", cfg.Router.Routes[1].Name);
            Assert.Equal("remote-dns", cfg.Router.Routes[1].Resolver);
            Assert.Contains("CN", cfg.Router.Routes[1].ToGeoIpCountries);
            Assert.Contains(cfg.Router.Routes, r => r.Name == "custom-keep");
            var verify = Assert.Single(cfg.Router.Routes, r => r.Name == "cn-verify-ip");
            Assert.Equal("system", verify.Resolver);
            Assert.Contains("geolocation-!cn@cn", verify.ToDomainSets);
            Assert.Contains("CN", verify.ToMatchedDomainExpectedGeoIpCountries);

            var issues = ConfigValidator.Validate(cfg);
            Assert.DoesNotContain(issues, i => i.Severity == IssueSeverity.Error);

            // Second apply is idempotent.
            var second = RuleSetService.ApplyRecommendedRouting(cfg);
            Assert.Equal(0, second.RoutesAdded);
            Assert.Equal(0, second.DomainSetsApplied);
            Assert.Equal(0, second.PrefixSetsApplied);
        }
        finally
        {
            AppPaths.UseDataRootForTests(null);
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
