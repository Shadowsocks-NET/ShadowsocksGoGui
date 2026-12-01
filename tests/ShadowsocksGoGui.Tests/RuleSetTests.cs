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
}
