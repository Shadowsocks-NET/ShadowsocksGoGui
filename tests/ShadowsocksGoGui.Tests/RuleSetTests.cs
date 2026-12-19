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
}
