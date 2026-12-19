using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class PrivacyTests
{
    [Fact]
    public void RedactUrl_HidesPathAndQuery()
    {
        var redacted = PrivacyText.RedactUrl("https://example.com/api/v1/sub/secret-token?token=abc");

        Assert.Equal("https://example.com/…?…", redacted);
        Assert.DoesNotContain("secret-token", redacted);
        Assert.DoesNotContain("abc", redacted);
    }

    [Fact]
    public void SourceLabel_ReturnsHostForUrlsAndFileNameForPaths()
    {
        Assert.Equal("example.com", PrivacyText.SourceLabel("https://example.com/rules.txt?sig=secret"));
        Assert.Equal("rules.txt", PrivacyText.SourceLabel("/home/user/rules.txt"));
    }

    [Theory]
    [InlineData("""{"level":"info","targetAddress":"example.com:443","username":"alice"}""")]
    [InlineData("""level=info targetAddress=example.com:443 username=alice""")]
    public void RedactLogLine_RemovesTargetAndUser(string line)
    {
        var redacted = PrivacyText.RedactLogLine(line);

        Assert.DoesNotContain("example.com", redacted);
        Assert.DoesNotContain("alice", redacted);
        Assert.Contains("<redacted>", redacted);
    }

    [Theory]
    [InlineData("http://example.com/sub")]
    [InlineData("ftp://example.com/sub")]
    [InlineData("/relative/path")]
    [InlineData("")]
    public void TryParseHttps_RejectsNonHttps(string url)
    {
        Assert.False(SafeHttp.TryParseHttps(url, out _, out _));
    }

    [Fact]
    public void TryParseHttps_AcceptsHttps()
    {
        Assert.True(SafeHttp.TryParseHttps("https://example.com/sub?token=x", out var uri, out _));
        Assert.Equal("example.com", uri.Host);
    }

    [Fact]
    public void ProtectedFile_RoundtripsSubscriptions()
    {
        const string plaintext = """{"subscriptions":[]}""";

        var stored = ProtectedFile.Protect(plaintext);

        Assert.True(stored.Success);
        if (OperatingSystem.IsWindows())
            Assert.NotEqual(plaintext, stored.Text);
        var loaded = ProtectedFile.Unprotect(stored.Text);
        Assert.True(loaded.Success);
        Assert.Equal(plaintext, loaded.Text);
        var legacy = ProtectedFile.Unprotect(plaintext);
        Assert.True(legacy.Success);
        Assert.Equal(plaintext, legacy.Text);
    }

    [Fact]
    public void ProtectedFile_InvalidEnvelopeFailsClosed()
    {
        var result = ProtectedFile.Unprotect("""{"v":1,"data":"not-base64"}""");

        Assert.False(result.Success);
        Assert.Equal("", result.Text);
        Assert.NotEqual("", result.Error);
    }

    [Fact]
    public void ProtectedFile_EncryptedEnvelopeIsNotTreatedAsPlaintext()
    {
        var result = ProtectedFile.Unprotect("""{"v":1,"data":"AAAA"}""");

        Assert.False(result.Success);
        Assert.Equal("", result.Text);
    }

    [Fact]
    public void UnsupportedNodes_DoNotKeepSecrets()
    {
        const string payload = """
            {
              "servers": [
                {
                  "name": "plugin-node",
                  "method": "2022-blake3-aes-128-gcm",
                  "server": "example.com",
                  "server_port": 8388,
                  "password": "AAECAwQFBgcICQoLDA0ODw==",
                  "plugin": "obfs-local"
                },
                {
                  "name": "legacy",
                  "method": "aes-256-gcm",
                  "server": "legacy.example.com",
                  "server_port": 8389,
                  "password": "AAECAwQFBgcICQoLDA0ODw=="
                }
              ]
            }
            """;

        var (nodes, skipped, error) = SubscriptionService.ParseSubscription(payload);

        Assert.Null(error);
        Assert.Equal(0, skipped);
        Assert.All(nodes, n =>
        {
            Assert.False(n.Supported);
            Assert.Equal("", n.Password);
            Assert.Empty(n.IdentityPsks);
        });
    }

    [Fact]
    public void Scrub_RedactsCanonicalizedAndRedirectedUrls()
    {
        const string secret = "HTTPS://Example.COM:443/sub/secret-token?key=123";
        const string error = "GET https://example.com/sub/secret-token?key=123 redirected to https://cdn.example.net/dl?token=xyz failed.";

        var scrubbed = PrivacyText.Scrub(secret, error);

        Assert.DoesNotContain("secret-token", scrubbed);
        Assert.DoesNotContain("key=123", scrubbed);
        Assert.DoesNotContain("token=xyz", scrubbed);
    }

    [Fact]
    public void RedactLogLine_HandlesEscapedQuotesInJsonStrings()
    {
        const string line = """{"username":"alice\"secret-tail","targetAddress":"a\"b.example.com:443"}""";

        var redacted = PrivacyText.RedactLogLine(line);

        Assert.DoesNotContain("secret-tail", redacted);
        Assert.DoesNotContain("example.com", redacted);
    }

    [Fact]
    public void ProtectedFile_HandlesBomPrefixedEnvelope()
    {
        var result = ProtectedFile.Unprotect("\uFEFF{\"v\":1,\"data\":\"not-base64\"}");

        Assert.False(result.Success);
        Assert.Equal("", result.Text);
    }
}
