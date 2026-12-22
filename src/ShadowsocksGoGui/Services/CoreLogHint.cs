using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;

namespace ShadowsocksGoGui.Services;

/// <summary>A user-facing diagnostic hint matched against a shadowsocks-go core log line.</summary>
public sealed record CoreLogHintMatch(
    string Id,
    string TitleKey,
    string DetailKey,
    CoreLogSeverity Severity,
    bool SurfaceInBanner = true);

/// <summary>
/// Matches raw or stamped shadowsocks-go log lines against known upstream log messages and
/// underlying Go/ss2022/DNS/router errors to produce concise, localized troubleshooting hints.
/// Uses a SIMD <see cref="SearchValues{T}"/> pre-filter so non-matching lines exit in one pass.
/// </summary>
public static class CoreLogHint
{
    private sealed record Rule(
        CoreLogHintMatch Match,
        string[] AnyOf,
        string[]? AlsoAnyOf = null);

    // Ordered from highest specificity to lowest so specific root causes (e.g. clock skew,
    // port conflict, rejected route) win over generic outer log messages.
    private static readonly Rule[] Rules =
    [
        // --- Startup, config & OS errors (cmd/shadowsocks-go, service, router) ---
        new(
            new CoreLogHintMatch("loggerBuildFailed", "logHint.loggerBuildFailed.title", "logHint.loggerBuildFailed.detail", CoreLogSeverity.Error),
            ["Failed to build logger:"]),
        new(
            new CoreLogHintMatch("portInUse", "logHint.portInUse.title", "logHint.portInUse.detail", CoreLogSeverity.Error),
            ["address already in use", "Only one usage of each socket address"]),
        new(
            new CoreLogHintMatch("permissionDenied", "logHint.permissionDenied.title", "logHint.permissionDenied.detail", CoreLogSeverity.Error),
            ["permission denied", "access permissions"],
            ["Failed to start service", "Failed to create service manager", "Failed to load config", "bind:", "listen ", "open "]),
        new(
            new CoreLogHintMatch("geoipLoadFailed", "logHint.geoipLoadFailed.title", "logHint.geoipLoadFailed.detail", CoreLogSeverity.Error),
            ["failed to read GeoLite2-Country database"]),
        new(
            new CoreLogHintMatch("ruleSetLoadFailed", "logHint.ruleSetLoadFailed.title", "logHint.ruleSetLoadFailed.detail", CoreLogSeverity.Error),
            ["failed to load domain set", "failed to load prefix set"]),
        new(
            new CoreLogHintMatch("configLoadFailed", "logHint.configLoadFailed.title", "logHint.configLoadFailed.detail", CoreLogSeverity.Error),
            ["Failed to load config"]),
        new(
            new CoreLogHintMatch("serviceManagerFailed", "logHint.serviceManagerFailed.title", "logHint.serviceManagerFailed.detail", CoreLogSeverity.Error),
            ["Failed to create service manager"]),
        new(
            new CoreLogHintMatch("serviceStartFailed", "logHint.serviceStartFailed.title", "logHint.serviceStartFailed.detail", CoreLogSeverity.Error),
            ["Failed to start service"]),
        new(
            new CoreLogHintMatch("obsoleteConfig", "logHint.obsoleteConfig.title", "logHint.obsoleteConfig.detail", CoreLogSeverity.Warn),
            ["is obsolete and will be removed", "are deprecated and will be removed"]),

        // --- Shadowsocks 2022 crypto, clock, replay & session (ss2022/) ---
        new(
            new CoreLogHintMatch("ss2022ClockSkew", "logHint.ss2022ClockSkew.title", "logHint.ss2022ClockSkew.detail", CoreLogSeverity.Error),
            ["time diff is over 30 seconds"]),
        new(
            new CoreLogHintMatch("ss2022UnknownUpsk", "logHint.ss2022UnknownUpsk.title", "logHint.ss2022UnknownUpsk.detail", CoreLogSeverity.Warn),
            ["decrypted identity header does not match any known uPSK"]),
        new(
            new CoreLogHintMatch("ss2022AuthMismatch", "logHint.ss2022AuthMismatch.title", "logHint.ss2022AuthMismatch.detail", CoreLogSeverity.Warn),
            [
                "client salt in response header does not match request",
                "header type mismatch",
                "message authentication failed",
                "unsafe stream prefix mismatch",
            ]),
        new(
            new CoreLogHintMatch("ss2022Replay", "logHint.ss2022Replay.title", "logHint.ss2022Replay.detail", CoreLogSeverity.Warn),
            ["detected replay", "repeated salt"]),
        new(
            new CoreLogHintMatch("ss2022UdpSessionChurn", "logHint.ss2022UdpSessionChurn.title", "logHint.ss2022UdpSessionChurn.detail", CoreLogSeverity.Warn),
            ["server session changed more than once during the last minute"]),

        // --- DNS resolver (dns/dns.go) ---
        new(
            new CoreLogHintMatch("dnsUdpTimeout", "logHint.dnsUdpTimeout.title", "logHint.dnsUdpTimeout.detail", CoreLogSeverity.Warn),
            ["DNS lookup via UDP timed out"]),
        new(
            new CoreLogHintMatch("dnsTcpDialFailed", "logHint.dnsTcpDialFailed.title", "logHint.dnsTcpDialFailed.detail", CoreLogSeverity.Warn),
            ["Failed to dial TCP DNS server"]),
        new(
            new CoreLogHintMatch("dnsExpiredCache", "logHint.dnsExpiredCache.title", "logHint.dnsExpiredCache.detail", CoreLogSeverity.Warn),
            ["DNS lookup failed, returning expired cached result"]),
        new(
            new CoreLogHintMatch("dnsNonSuccess", "logHint.dnsNonSuccess.title", "logHint.dnsNonSuccess.detail", CoreLogSeverity.Warn),
            ["Received non-success UDP DNS response", "Received non-success TCP DNS response"]),
        new(
            new CoreLogHintMatch("dnsBadResponse", "logHint.dnsBadResponse.title", "logHint.dnsBadResponse.detail", CoreLogSeverity.Warn),
            [
                "Failed to unpack UDP DNS response packet",
                "Failed to parse UDP DNS response",
                "Failed to parse TCP DNS response",
                "TCP DNS response length is zero",
            ]),
        new(
            new CoreLogHintMatch("dnsUnknownServer", "logHint.dnsUnknownServer.title", "logHint.dnsUnknownServer.detail", CoreLogSeverity.Warn),
            ["Ignoring UDP DNS response packet from unknown server"]),
        new(
            new CoreLogHintMatch("dnsNoIps", "logHint.dnsNoIps.title", "logHint.dnsNoIps.detail", CoreLogSeverity.Warn),
            ["domain name has no associated IP addresses"]),
        new(
            new CoreLogHintMatch("dnsLookupFailed", "logHint.dnsLookupFailed.title", "logHint.dnsLookupFailed.detail", CoreLogSeverity.Warn),
            ["name lookup failed"]),

        // --- Routing & outbound connectivity (router/route.go, service/tcp.go, service/udp_*.go) ---
        new(
            new CoreLogHintMatch("routeRejected", "logHint.routeRejected.title", "logHint.routeRejected.detail", CoreLogSeverity.Info, SurfaceInBanner: false),
            ["Failed to get TCP client for client connection", "Failed to get UDP client for new NAT session"],
            ["rejected"]),
        new(
            new CoreLogHintMatch("networkDisabled", "logHint.networkDisabled.title", "logHint.networkDisabled.detail", CoreLogSeverity.Warn),
            ["this network (tcp or udp) is disabled"]),
        new(
            new CoreLogHintMatch("outboundTimeout", "logHint.outboundTimeout.title", "logHint.outboundTimeout.detail", CoreLogSeverity.Warn),
            ["Failed to open outgoing connection"],
            ["i/o timeout", "deadline exceeded"]),
        new(
            new CoreLogHintMatch("outboundRefused", "logHint.outboundRefused.title", "logHint.outboundRefused.detail", CoreLogSeverity.Warn),
            ["Failed to open outgoing connection"],
            ["connection refused", "actively refused"]),
        new(
            new CoreLogHintMatch("outboundReset", "logHint.outboundReset.title", "logHint.outboundReset.detail", CoreLogSeverity.Warn),
            ["Failed to open outgoing connection"],
            ["connection reset", "forcibly closed"]),
        new(
            new CoreLogHintMatch("outboundNoSuchHost", "logHint.outboundNoSuchHost.title", "logHint.outboundNoSuchHost.detail", CoreLogSeverity.Warn),
            ["Failed to open outgoing connection"],
            ["no such host"]),
        new(
            new CoreLogHintMatch("outboundFailed", "logHint.outboundFailed.title", "logHint.outboundFailed.detail", CoreLogSeverity.Warn),
            ["Failed to open outgoing connection"]),

        // --- Inbound handshake & TCP relay (service/tcp.go, socks5/stream.go) ---
        new(
            new CoreLogHintMatch("inboundAuthFailed", "logHint.inboundAuthFailed.title", "logHint.inboundAuthFailed.detail", CoreLogSeverity.Warn),
            ["Failed to complete handshake with client"],
            ["incorrect username or password", "no acceptable authentication method"]),
        new(
            new CoreLogHintMatch("inboundHandshakeFailed", "logHint.inboundHandshakeFailed.title", "logHint.inboundHandshakeFailed.detail", CoreLogSeverity.Warn),
            ["Failed to complete handshake with client"]),
        new(
            new CoreLogHintMatch("relayCopyFailed", "logHint.relayCopyFailed.title", "logHint.relayCopyFailed.detail", CoreLogSeverity.Warn),
            ["Bidirectional copy failed"]),

        // --- UDP relay & MTU (service/udp_*.go, zerocopy/packet.go, conn/flags.go) ---
        new(
            new CoreLogHintMatch("udpMtuTooLarge", "logHint.udpMtuTooLarge.title", "logHint.udpMtuTooLarge.detail", CoreLogSeverity.Warn),
            [
                "payload too big to pack",
                "Payload too large to send to client",
                "the packet is larger than the supplied buffer",
            ]),
        new(
            new CoreLogHintMatch("udpRelayFailed", "logHint.udpRelayFailed.title", "logHint.udpRelayFailed.detail", CoreLogSeverity.Warn),
            [
                "Failed to write packet to natConn",
                "Failed to read packet from natConn",
                "Failed to batch write packets to natConn",
                "Failed to batch read packets to natConn",
            ]),
    ];

    private static readonly SearchValues<string> AllPrimaryTriggers = SearchValues.Create(
        Rules.SelectMany(static r => r.AnyOf).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
        StringComparison.OrdinalIgnoreCase);

    public static CoreLogHintMatch? Match(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;

        var span = line.AsSpan();
        if (span.Contains("[gui] ", StringComparison.OrdinalIgnoreCase) ||
            span.Contains("[core] ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (CoreLogFilter.IsExplicitInfoOrDebug(line))
            return null;

        if (!span.ContainsAny(AllPrimaryTriggers))
            return null;

        foreach (var rule in Rules)
        {
            if (!ContainsAny(span, rule.AnyOf))
                continue;
            if (rule.AlsoAnyOf is not null && !ContainsAny(span, rule.AlsoAnyOf))
                continue;
            return rule.Match;
        }

        return null;
    }

    /// <summary>Returns the most recent matching hint from a list of log lines, scanning newest first.</summary>
    public static CoreLogHintMatch? FindLatest(IReadOnlyList<string> lines, bool bannerOnly = false)
    {
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var hint = Match(lines[i]);
            if (hint is not null && (!bannerOnly || hint.SurfaceInBanner))
                return hint;
        }
        return null;
    }

    private static bool ContainsAny(ReadOnlySpan<char> text, string[] patterns)
    {
        foreach (var pattern in patterns)
        {
            if (text.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
