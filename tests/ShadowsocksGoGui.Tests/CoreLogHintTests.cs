using System;
using System.Diagnostics;
using System.Threading.Tasks;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class CoreLogHintTests
{
    [Theory]
    // shadowsocks-go v1.15.x -zapConf console-nocolor (space-separated)
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN DNS lookup via UDP timed out {\"resolver\":\"r1\"}", CoreLogSeverity.Warn)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 ERROR Failed to start service {\"error\":\"bind: address already in use\"}", CoreLogSeverity.Error)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 FATAL Failed to load config {\"confPath\":\"config.json\"}", CoreLogSeverity.Error)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 INFO Bidirectional copy started {\"targetAddress\":\"warn.example.com:443\"}", CoreLogSeverity.Info)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 DEBUG Matched route for TCP connection {\"route\":\"error-test\"}", CoreLogSeverity.Info)]
    // shadowsocks-go console-notime / systemd
    [InlineData("09:36:13 WARN Failed to open outgoing connection {\"error\":\"i/o timeout\"}", CoreLogSeverity.Warn)]
    [InlineData("09:36:13 ERROR Failed to accept TCP connection {\"error\":\"too many open files\"}", CoreLogSeverity.Error)]
    // shadowsocks-go main branch tslog (tint-text / slog-text / slog-json)
    [InlineData("09:36:13 Aug 31 09:36:13.123 WRN DNS lookup via UDP timed out resolver=r1", CoreLogSeverity.Warn)]
    [InlineData("09:36:13 Aug 31 09:36:13.123 ERR Failed to start service err=\"bind: address already in use\"", CoreLogSeverity.Error)]
    [InlineData("09:36:13 Aug 31 09:36:13.123 INF Ready services=2", CoreLogSeverity.Info)]
    [InlineData("09:36:13 time=2026-08-31T09:36:13.123+08:00 level=WARN msg=\"DNS lookup via UDP timed out\"", CoreLogSeverity.Warn)]
    [InlineData("09:36:13 {\"time\":\"2026-08-31T09:36:13Z\",\"level\":\"ERROR\",\"msg\":\"Failed to start service\"}", CoreLogSeverity.Error)]
    // Pre-logger stderr failure in cmd/shadowsocks-go/main.go
    [InlineData("09:36:13 Failed to build logger: invalid preset", CoreLogSeverity.Error)]
    public void CoreLogFilter_ClassifiesShadowsocksGoFormatsAccurately(string line, CoreLogSeverity expected)
    {
        Assert.Equal(expected, CoreLogFilter.Classify(line));
    }

    [Theory]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN DNS lookup via UDP timed out {\"resolver\":\"cn\",\"name\":\"example.com.\"}", "dnsUdpTimeout", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to dial TCP DNS server {\"resolver\":\"remote\",\"error\":\"i/o timeout\"}", "dnsTcpDialFailed", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN DNS lookup failed, returning expired cached result {\"resolver\":\"cn\"}", "dnsExpiredCache", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Received non-success UDP DNS response {\"rcode\":\"RCodeServerFailure\"}", "dnsNonSuccess", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to unpack UDP DNS response packet {\"error\":\"packet too small\"}", "dnsBadResponse", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Ignoring UDP DNS response packet from unknown server", "dnsUnknownServer", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to open outgoing connection {\"error\":\"domain name has no associated IP addresses\"}", "dnsNoIps", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to open outgoing connection {\"error\":\"time diff is over 30 seconds\"}", "ss2022ClockSkew", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to complete handshake with client {\"error\":\"decrypted identity header does not match any known uPSK\"}", "ss2022UnknownUpsk", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to complete handshake with client {\"error\":\"cipher: message authentication failed\"}", "ss2022AuthMismatch", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to complete handshake with client {\"error\":\"detected replay: repeated salt\"}", "ss2022Replay", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to unpack packet from natConn {\"error\":\"server session changed more than once during the last minute\"}", "ss2022UdpSessionChurn", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to get TCP client for client connection {\"error\":\"rejected\"}", "routeRejected", false)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to get UDP client for new NAT session {\"error\":\"this network (tcp or udp) is disabled\"}", "networkDisabled", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to open outgoing connection {\"error\":\"dial tcp 1.2.3.4:443: i/o timeout\"}", "outboundTimeout", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to open outgoing connection {\"error\":\"connectex: No connection could be made because the target machine actively refused it.\"}", "outboundRefused", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to open outgoing connection {\"error\":\"read: connection reset by peer\"}", "outboundReset", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to open outgoing connection {\"error\":\"lookup bad.invalid: no such host\"}", "outboundNoSuchHost", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to complete handshake with client {\"error\":\"incorrect username or password\"}", "inboundAuthFailed", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to pack packet for natConn {\"error\":\"payload too big to pack\"}", "udpMtuTooLarge", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 WARN Failed to write packet to natConn {\"error\":\"network is unreachable\"}", "udpRelayFailed", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 ERROR Failed to start service {\"error\":\"listen tcp 127.0.0.1:1080: bind: Only one usage of each socket address (protocol/network address/port) is normally permitted.\"}", "portInUse", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 FATAL Failed to create service manager {\"error\":\"failed to read GeoLite2-Country database: open Country.mmdb: no such file\"}", "geoipLoadFailed", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 FATAL Failed to create service manager {\"error\":\"failed to load domain set \\\"cn\\\": open cn.txt: no such file\"}", "ruleSetLoadFailed", true)]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 FATAL Failed to load config {\"confPath\":\"default.json\",\"error\":\"invalid character\"}", "configLoadFailed", true)]
    [InlineData("09:36:13 Failed to build logger: invalid preset", "loggerBuildFailed", true)]
    public void CoreLogHint_MatchesKnownShadowsocksGoMessagesAndHasLocalizedStrings(string line, string expectedId, bool expectedBanner)
    {
        var match = CoreLogHint.Match(line);

        Assert.NotNull(match);
        Assert.Equal(expectedId, match.Id);
        Assert.Equal(expectedBanner, match.SurfaceInBanner);

        var prevLang = Loc.Language;
        try
        {
            Loc.SetLanguage(Loc.ZhHans);
            Assert.NotEqual(match.TitleKey, Loc.T(match.TitleKey));
            Assert.NotEqual(match.DetailKey, Loc.T(match.DetailKey));

            Loc.SetLanguage(Loc.English);
            Assert.NotEqual(match.TitleKey, Loc.T(match.TitleKey));
            Assert.NotEqual(match.DetailKey, Loc.T(match.DetailKey));
        }
        finally
        {
            Loc.SetLanguage(prevLang);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("09:36:13 [gui] started shadowsocks-go (pid 123)")]
    [InlineData("09:36:13 [core] process exited (code 1)")]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 INFO Bidirectional copy started {\"targetAddress\":\"rejected.example.com:443\"}")]
    [InlineData("09:36:13 Aug 31 09:36:13.123 INF Started stream relay service TCP listener")]
    [InlineData("09:36:13 2026-08-31T09:36:13.123+0800 DEBUG Matched route for TCP connection {\"route\":\"rejected\"}")]
    public void CoreLogHint_IgnoresNormalInfoDebugAndWrapperLines(string line)
    {
        Assert.Null(CoreLogHint.Match(line));
    }

    [Fact]
    public void CoreLogFilter_MatchesLocalizedHintQuery()
    {
        var prevLang = Loc.Language;
        try
        {
            Loc.SetLanguage(Loc.ZhHans);
            const string line = "09:36:13 2026-08-31T09:36:13.123+0800 WARN DNS lookup via UDP timed out {\"resolver\":\"r1\"}";
            var entry = new CoreLogEntry(line, CoreLogFilter.Classify(line), CoreLogHint.Match(line));

            Assert.Equal(CoreLogSeverity.Warn, entry.Severity);
            Assert.True(CoreLogFilter.Matches(entry, CoreLogFilterMode.WarnAndError, "超时"));
            Assert.False(CoreLogFilter.Matches(entry, CoreLogFilterMode.ErrorOnly, "超时"));
        }
        finally
        {
            Loc.SetLanguage(prevLang);
        }
    }

    [Fact]
    public async Task CoreService_EarlyExit_IncludesMatchedHintFromStderr()
    {
        var prevLang = Loc.Language;
        try
        {
            Loc.SetLanguage(Loc.ZhHans);
            using var core = new CoreService(_ => { });
            var psi = CreateStderrAndExitStartInfo(
                "2026-08-31T09:36:13.123+0800 ERROR Failed to start service {\"error\":\"listen tcp 127.0.0.1:1080: bind: address already in use\"}",
                1);

            var result = await core.StartProcessAsync(psi, null, TimeSpan.FromMilliseconds(350));

            Assert.False(result.Success);
            Assert.Contains(Loc.T("logHint.portInUse.title"), result.Message);
        }
        finally
        {
            Loc.SetLanguage(prevLang);
        }
    }

    private static ProcessStartInfo CreateStderrAndExitStartInfo(string stderrLine, int exitCode)
    {
        if (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo("powershell.exe")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-Command");
            var escaped = stderrLine.Replace("'", "''");
            psi.ArgumentList.Add($"[Console]::Error.WriteLine('{escaped}'); exit {exitCode}");
            return psi;
        }

        var unixPsi = new ProcessStartInfo("/bin/sh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        unixPsi.ArgumentList.Add("-c");
        var unixEscaped = stderrLine.Replace("'", "'\\''");
        unixPsi.ArgumentList.Add($"printf '%s\\n' '{unixEscaped}' >&2; exit {exitCode}");
        return unixPsi;
    }
}
