using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace ShadowsocksGoGui.Services;

/// <summary>Zero-allocation span helpers for Go-style <c>host:port</c> addresses.</summary>
internal static class HostPort
{
    /// <summary>
    /// Splits <c>host:port</c>, <c>[ipv6]:port</c>, or <c>:port</c> into host and port slices.
    /// For bare addresses without a port, <paramref name="port"/> is empty and <paramref name="host"/> is the whole trimmed span.
    /// </summary>
    public static void Split(ReadOnlySpan<char> address, out ReadOnlySpan<char> host, out ReadOnlySpan<char> port)
    {
        var trimmed = address.Trim();
        if (trimmed.IsEmpty)
        {
            host = default;
            port = default;
            return;
        }

        if (trimmed[0] == ':')
        {
            host = default;
            port = trimmed.Slice(1);
            return;
        }

        if (trimmed[0] == '[')
        {
            var close = trimmed.IndexOf(']');
            if (close > 0 && trimmed.Length > close + 1 && trimmed[close + 1] == ':')
            {
                host = trimmed.Slice(0, close + 1);
                port = trimmed.Slice(close + 2);
                return;
            }
            host = trimmed;
            port = default;
            return;
        }

        var firstColon = trimmed.IndexOf(':');
        var lastColon = trimmed.LastIndexOf(':');
        if (lastColon <= 0 || firstColon != lastColon)
        {
            host = trimmed;
            port = default;
            return;
        }

        host = trimmed.Slice(0, lastColon);
        port = trimmed.Slice(lastColon + 1);
    }

    /// <summary>
    /// Parses a strict <c>host:port</c> or <c>[ipv6]:port</c> endpoint (non-empty host, valid port 1..65535).
    /// </summary>
    public static bool TryParseStrict(ReadOnlySpan<char> endpoint, bool requireValidIpv6, out ReadOnlySpan<char> host, out int port)
    {
        host = default;
        port = 0;
        var trimmed = endpoint.Trim();
        if (trimmed.IsEmpty)
            return false;

        ReadOnlySpan<char> portSpan;
        if (trimmed[0] == '[')
        {
            var end = trimmed.IndexOf(']');
            if (end <= 1 || trimmed.Length <= end + 2 || trimmed[end + 1] != ':')
                return false;
            host = trimmed.Slice(1, end - 1);
            if (requireValidIpv6 && (!IPAddress.TryParse(host, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6))
                return false;
            portSpan = trimmed.Slice(end + 2);
        }
        else
        {
            var firstColon = trimmed.IndexOf(':');
            var lastColon = trimmed.LastIndexOf(':');
            if (lastColon <= 0 || firstColon != lastColon)
                return false;
            host = trimmed.Slice(0, lastColon);
            foreach (var c in host)
            {
                if (char.IsWhiteSpace(c))
                    return false;
            }
            portSpan = trimmed.Slice(lastColon + 1);
        }

        return int.TryParse(portSpan, NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
               port is > 0 and <= 65535;
    }

    /// <summary>True when a listener address targets loopback only (rejects wildcard <c>:port</c>, <c>0.0.0.0</c>, <c>::</c>).</summary>
    public static bool IsLoopbackListener(ReadOnlySpan<char> address)
    {
        var host = address.Trim();
        if (host.IsEmpty)
            return false;

        if (host[0] == '[')
        {
            var end = host.IndexOf(']');
            if (end <= 1)
                return false;
            host = host.Slice(1, end - 1);
        }
        else
        {
            var colon = host.LastIndexOf(':');
            if (colon >= 0)
                host = host.Slice(0, colon);
        }

        if (host.IsEmpty)
            return false;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        return IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip);
    }

    public static bool IsWildcardHost(ReadOnlySpan<char> host) =>
        host.IsEmpty ||
        host.Equals("0.0.0.0", StringComparison.Ordinal) ||
        host.Equals("::", StringComparison.Ordinal) ||
        host.Equals("[::]", StringComparison.Ordinal) ||
        host.Equals("*", StringComparison.Ordinal);
}
