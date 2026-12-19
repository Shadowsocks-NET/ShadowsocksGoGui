using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Models;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Services;

public enum IssueSeverity
{
    Error,
    Warning,
}

public sealed class ValidationIssue
{
    public IssueSeverity Severity { get; init; }
    public string Key { get; init; } = "";
    public object?[] Args { get; init; } = Array.Empty<object?>();
    public string Path { get; init; } = "";

    public string Message
    {
        get
        {
            try { return Loc.F(Key, Args); }
            catch { return Key; }
        }
    }
}

/// <summary>
/// Mirrors the validation performed by shadowsocks-go's loader where it is cheap and certain,
/// plus a few warnings for settings that are accepted but surprising.
/// </summary>
public static class ConfigValidator
{
    /// <summary>Validates a core configuration and reports issues found.</summary>
    /// <param name="relativePathBase">Directory used to resolve relative file paths; defaults to the process current directory.</param>
    public static List<ValidationIssue> Validate(ConfigFile cfg, string? relativePathBase = null)
    {
        var issues = new List<ValidationIssue>();
        var pathBase = string.IsNullOrWhiteSpace(relativePathBase) ? Environment.CurrentDirectory : relativePathBase;
        void Err(string key, string path, params object?[] args) =>
            issues.Add(new ValidationIssue { Severity = IssueSeverity.Error, Key = key, Path = path, Args = args });
        void Warn(string key, string path, params object?[] args) =>
            issues.Add(new ValidationIssue { Severity = IssueSeverity.Warning, Key = key, Path = path, Args = args });

        var serverNames = new HashSet<string>(StringComparer.Ordinal);
        var clientNames = new HashSet<string>(StringComparer.Ordinal);
        var groupNames = new HashSet<string>(StringComparer.Ordinal);
        var resolverNames = new HashSet<string>(StringComparer.Ordinal);
        var certNames = new HashSet<string>(StringComparer.Ordinal);
        var poolNames = new HashSet<string>(StringComparer.Ordinal);
        var domainSetNames = new HashSet<string>(StringComparer.Ordinal);
        var prefixSetNames = new HashSet<string>(StringComparer.Ordinal);

        // Certificate names must be known before servers/API are checked.
        foreach (var cl in cfg.Certs.CertLists)
            if (!string.IsNullOrWhiteSpace(cl.Name) && !certNames.Add(cl.Name))
                Err("v.certDup", "certs.certLists", cl.Name);
        foreach (var pool in cfg.Certs.X509CertPools)
            if (!string.IsNullOrWhiteSpace(pool.Name) && !poolNames.Add(pool.Name))
                Err("v.poolDup", "certs.x509CertPools", pool.Name);

        // ------------------------------------------------------------------
        // Servers
        // ------------------------------------------------------------------
        if (cfg.Servers.Count == 0)
            Err("v.noServers", "servers");

        // Share TCP/UDP listener address sets across servers so cross-server port conflicts are caught.
        // Value is true when every existing listener on that address has reusePort enabled.
        var tcpAddresses = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var udpAddresses = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < cfg.Servers.Count; i++)
        {
            var s = cfg.Servers[i];
            var path = $"servers[{i}]";
            var label = string.IsNullOrWhiteSpace(s.Name) ? $"servers[{i}]" : s.Name;
            if (string.IsNullOrWhiteSpace(s.Name))
                Err("v.serverNameEmpty", path, i + 1);
            else if (!serverNames.Add(s.Name))
                Err("v.dupServerName", path, s.Name);

            if (!Protocols.ServerProtocols.Contains(s.Protocol))
                Err("v.serverProtocolUnknown", path, label, s.Protocol);

            var hasListener = s.TcpListeners.Count > 0 || s.UdpListeners.Count > 0 || s.UnixListeners.Count > 0 ||
                              (s.Listen.Length > 0 && (s.EnableTcp || s.EnableUdp));
            if (!hasListener)
                Err("v.serverNoListeners", path, label);

            if (Protocols.IsDirect(s.Protocol) && string.IsNullOrWhiteSpace(s.TunnelRemoteAddress))
                Err("v.serverDirectNeedsTunnel", path, label);

            if (Protocols.IsHttp(s.Protocol))
            {
                if (s.Http.EnableTls)
                {
                    if (string.IsNullOrWhiteSpace(s.Http.CertList))
                        Err("v.serverHttpTlsNoCert", path, label);
                    else if (!certNames.Contains(s.Http.CertList))
                        Err("v.serverHttpUnknownCert", path, label, s.Http.CertList);
                }
                if (s.Http.ClientCas.Length > 0 && !poolNames.Contains(s.Http.ClientCas))
                    Err("v.unknownPool", path, label, s.Http.ClientCas);
            }

            if (Protocols.IsSs2022(s.Protocol))
            {
                CheckPsk(s.Psk, s.Protocol, "v.serverPskMissing", "v.serverPskBadLength", "v.serverPskNotBase64", path, label, Err);
            }

            if (s.PaddingPolicy is not ("" or "PadPlainDNS" or "PadAll" or "NoPadding"))
                Err("v.badPaddingPolicy", path, s.PaddingPolicy);
            if (s.RejectPolicy is not ("" or "JustClose" or "ForceReset" or "CloseWriteDrain" or "ReplyWithGibberish"))
                Err("v.badRejectPolicy", path, s.RejectPolicy);

            var hasUdp = s.UdpListeners.Count > 0 || (s.EnableUdp && s.Listen.Length > 0) || s.TunnelUdpTargetOnly;
            if (hasUdp && s.Mtu > 0 && s.Mtu < 1280)
                Err("v.udpMtu", path, label);

            if (s.Listen.Length > 0 || s.EnableTcp || s.EnableUdp)
            {
                Warn("v.legacyServer", path, label);
                if (s.Listen.Length > 0)
                {
                    if (s.EnableTcp)
                        TrackListenerAddress(tcpAddresses, s.Listen, reusePort: false, path, Err);
                    if (s.EnableUdp)
                        TrackListenerAddress(udpAddresses, s.Listen, reusePort: false, path, Err);
                }
            }
            if (s.UnsafeFallbackAddress.Length > 0 || s.UnsafeRequestStreamPrefix.Length > 0 || s.UnsafeResponseStreamPrefix.Length > 0)
                Warn("v.unsafeTaint", path, label);

            for (var j = 0; j < s.TcpListeners.Count; j++)
            {
                var l = s.TcpListeners[j];
                CheckListener(l.Network, TcpNetworks, l.Address, $"{path}.tcpListeners[{j}]", label,
                    tcpAddresses, l.ReusePort, Err);
            }
            for (var j = 0; j < s.UdpListeners.Count; j++)
            {
                var l = s.UdpListeners[j];
                CheckListener(l.Network, UdpNetworks, l.Address, $"{path}.udpListeners[{j}]", label,
                    udpAddresses, l.ReusePort, Err);
            }
            for (var j = 0; j < s.UnixListeners.Count; j++)
            {
                var l = s.UnixListeners[j];
                if (l.Network is not ("unix" or "unixpacket"))
                    Err("v.listenerNetwork", $"{path}.unixListeners[{j}]", label, l.Network);
                if (string.IsNullOrWhiteSpace(l.Address))
                    Err("v.listenerAddressEmpty", $"{path}.unixListeners[{j}]", label);
            }
        }

        // ------------------------------------------------------------------
        // Clients
        // ------------------------------------------------------------------
        for (var i = 0; i < cfg.Clients.Count; i++)
        {
            var c = cfg.Clients[i];
            var label = string.IsNullOrWhiteSpace(c.Name) ? $"clients[{i}]" : c.Name;
            var path = $"clients[{label}]";
            if (string.IsNullOrWhiteSpace(c.Name))
                Err("v.clientNameEmpty", path, i + 1);
            else if (string.Equals(c.Name, "reject", StringComparison.Ordinal))
                Err("v.reservedClientName", path, label);
            else if (!clientNames.Add(c.Name))
                Err("v.clientDupName", path, c.Name);

            if (!Protocols.ClientProtocols.Contains(c.Protocol))
                Err("v.clientProtocolUnknown", path, label, c.Protocol);

            if (!Protocols.IsDirect(c.Protocol))
            {
                if (c.Endpoint.Length == 0 && c.TcpAddress.Length == 0 && c.UdpAddress.Length == 0)
                    Err("v.clientNoAddress", path, label);
                if (c.Endpoint.Length > 0 && (c.TcpAddress.Length > 0 || c.UdpAddress.Length > 0))
                    Err("v.clientAddressConflict", path, label);
                if (c.EnableTcp && c.Endpoint.Length == 0 && c.TcpAddress.Length == 0)
                    Err("v.clientNoTcpAddress", path, label);
                if (c.EnableUdp && c.Endpoint.Length == 0 && c.UdpAddress.Length == 0)
                    Err("v.clientNoUdpAddress", path, label);
            }
            if (c.EnableUdp && c.Mtu > 0 && c.Mtu < 1280)
                Err("v.udpMtu", path, label);
            if (c.PaddingPolicy is not ("" or "PadPlainDNS" or "PadAll" or "NoPadding"))
                Err("v.badPaddingPolicy", path, c.PaddingPolicy);

            if (Protocols.IsSs2022(c.Protocol))
            {
                CheckPsk(c.Psk, c.Protocol, "v.clientPskMissing", "v.clientPskBadLength", "v.clientPskNotBase64", path, label, Err);
                foreach (var ipsk in c.IPsks)
                {
                    var len = PskUtil.DecodedLength(ipsk);
                    var expected = PskUtil.ExpectedKeyLength(c.Protocol);
                    if (len != expected)
                        Err("v.clientIPskBadLength", path, label, expected);
                }
            }

            if (Protocols.IsHttp(c.Protocol))
            {
                if (c.Http.CertList.Length > 0 && !certNames.Contains(c.Http.CertList))
                    Err("v.clientHttpUnknownCert", path, label, c.Http.CertList);
                if (c.Http.RootCas.Length > 0 && !poolNames.Contains(c.Http.RootCas))
                    Err("v.unknownPool", path, label, c.Http.RootCas);
            }
        }

        // ------------------------------------------------------------------
        // Client groups
        // ------------------------------------------------------------------
        for (var i = 0; i < cfg.ClientGroups.Count; i++)
        {
            var g = cfg.ClientGroups[i];
            var label = string.IsNullOrWhiteSpace(g.Name) ? $"clientGroups[{i}]" : g.Name;
            var path = $"clientGroups[{label}]";
            if (string.IsNullOrWhiteSpace(g.Name))
                Err("v.groupNameEmpty", path, i + 1);
            else if (string.Equals(g.Name, "reject", StringComparison.Ordinal))
                Err("v.reservedClientName", path, label);
            else if (clientNames.Contains(g.Name))
                Err("v.groupClientCollision", path, g.Name);
            else if (!groupNames.Add(g.Name))
                Err("v.groupDupName", path, g.Name);

            if (g.Tcp.Clients.Count == 0 && g.Udp.Clients.Count == 0)
                Err("v.groupEmpty", path, label);

            foreach (var name in g.Tcp.Clients.Concat(g.Udp.Clients))
            {
                if (!clientNames.Contains(name))
                    Err("v.groupUnknownClient", path, label, name);
            }

            if (g.Tcp.Clients.Count > 0 && !IsValidGroupPolicy(g.Tcp.Policy))
                Err("v.groupBadPolicy", path, label, g.Tcp.Policy);
            if (g.Udp.Clients.Count > 0 && !IsValidGroupPolicy(g.Udp.Policy))
                Err("v.groupBadPolicy", path, label, g.Udp.Policy);
        }

        var allClients = clientNames.Concat(groupNames).ToHashSet(StringComparer.Ordinal);

        // ------------------------------------------------------------------
        // DNS resolvers
        // ------------------------------------------------------------------
        for (var i = 0; i < cfg.Dns.Count; i++)
        {
            var d = cfg.Dns[i];
            var label = string.IsNullOrWhiteSpace(d.Name) ? $"dns[{i}]" : d.Name;
            var path = $"dns[{label}]";
            if (string.IsNullOrWhiteSpace(d.Name))
                Err("v.dnsNameEmpty", path, i + 1);
            else if (!resolverNames.Add(d.Name))
                Err("v.dnsDupName", path, d.Name);

            if (d.Type is not ("" or "plain" or "system"))
                Err("v.dnsTypeUnknown", path, label, d.Type);

            if (d.Type == "system")
            {
                if (d.AddrPort.Length > 0 || d.TcpClientName.Length > 0 || d.UdpClientName.Length > 0)
                    Err("v.dnsSystemExtra", path, label);
            }
            else
            {
                if (d.AddrPort.Length == 0 || !LooksLikeHostPort(d.AddrPort))
                    Err("v.dnsNoAddr", path, label);
                if (d.TcpClientName.Length == 0 && d.UdpClientName.Length == 0)
                    Err("v.dnsNoClient", path, label);
                if (d.TcpClientName.Length > 0 && !allClients.Contains(d.TcpClientName))
                    Err("v.dnsUnknownClient", path, label, d.TcpClientName);
                if (d.UdpClientName.Length > 0 && !allClients.Contains(d.UdpClientName))
                    Err("v.dnsUnknownClient", path, label, d.UdpClientName);
            }
        }

        // ------------------------------------------------------------------
        // Router declarations
        // ------------------------------------------------------------------
        for (var i = 0; i < cfg.Router.DomainSets.Count; i++)
        {
            var ds = cfg.Router.DomainSets[i];
            if (string.IsNullOrWhiteSpace(ds.Name))
            {
                Err("v.domainSetNameEmpty", $"router.domainSets[{i}]", i + 1);
                continue;
            }
            if (!domainSetNames.Add(ds.Name))
                Err("v.dupDomainSet", "router.domainSets", ds.Name);
            if (ds.Type is not ("" or "text" or "gob"))
                Err("v.badSetType", "router.domainSets", ds.Name, ds.Type);
            WarnIfFileMissing(ds.Path, "router.domainSets", ds.Name, Warn, pathBase);
        }
        for (var i = 0; i < cfg.Router.PrefixSets.Count; i++)
        {
            var ps = cfg.Router.PrefixSets[i];
            if (string.IsNullOrWhiteSpace(ps.Name))
            {
                Err("v.prefixSetNameEmpty", $"router.prefixSets[{i}]", i + 1);
                continue;
            }
            if (!prefixSetNames.Add(ps.Name))
                Err("v.dupPrefixSet", "router.prefixSets", ps.Name);
            WarnIfFileMissing(ps.Path, "router.prefixSets", ps.Name, Warn, pathBase);
        }

        CheckDefaultClient(cfg.Router.DefaultTcpClientName, "router.defaultTcpClientName", "TCP", allClients, Err);
        CheckDefaultClient(cfg.Router.DefaultUdpClientName, "router.defaultUdpClientName", "UDP", allClients, Err);

        var geoNeeded = false;
        var hasResolver = cfg.Dns.Count > 0;
        var missingGeoDb = string.IsNullOrWhiteSpace(cfg.Router.GeoLite2CountryDbPath);

        for (var i = 0; i < cfg.Router.Routes.Count; i++)
        {
            var r = cfg.Router.Routes[i];
            var label = string.IsNullOrWhiteSpace(r.Name) ? $"routes[{i}]" : r.Name;
            var path = $"router.routes[{i}]";

            if (string.IsNullOrWhiteSpace(r.Name))
                Err("v.routeNameEmpty", path, i + 1);
            else if (r.Name == "default")
                Err("v.routeNameDefault", path, r.Name);

            if (string.IsNullOrWhiteSpace(r.Client))
                Err("v.routeClientEmpty", path, label);
            else if (r.Client != "reject" && !allClients.Contains(r.Client))
                Err("v.routeUnknownClient", path, label, r.Client);

            if (r.Resolver.Length > 0 && !resolverNames.Contains(r.Resolver))
                Err("v.routeUnknownResolver", path, label, r.Resolver);

            foreach (var s in r.FromServers)
                if (!serverNames.Contains(s))
                    Err("v.routeUnknownServer", path, label, s);

            foreach (var ds in r.ToDomainSets)
                if (!domainSetNames.Contains(ds))
                    Err("v.routeMissingDomainSet", path, label, ds);
            foreach (var ds in r.FromPrefixSets.Concat(r.ToPrefixSets).Concat(r.ToMatchedDomainExpectedPrefixSets))
                if (!prefixSetNames.Contains(ds))
                    Err("v.routeMissingPrefixSet", path, label, ds);

            var hasExpectedDomainRules = r.ToMatchedDomainExpectedPrefixes.Count > 0 ||
                                         r.ToMatchedDomainExpectedPrefixSets.Count > 0 ||
                                         r.ToMatchedDomainExpectedGeoIpCountries.Count > 0;
            if (hasExpectedDomainRules && r.ToDomains.Count == 0 && r.ToDomainSets.Count == 0)
                Err("v.routeNoDomainCriteria", path, label);

            var routeNeedsGeo = r.FromGeoIpCountries.Count > 0 || r.ToGeoIpCountries.Count > 0 || r.ToMatchedDomainExpectedGeoIpCountries.Count > 0;
            if (routeNeedsGeo)
            {
                geoNeeded = true;
                if (missingGeoDb)
                    Err("v.routeGeoNoDb", path, label);
            }

            var needsIpResolution = r.ToPrefixes.Count > 0 || r.ToPrefixSets.Count > 0 || r.ToGeoIpCountries.Count > 0;
            var needsResolver = hasExpectedDomainRules || (needsIpResolution && !r.DisableNameResolutionForIpRules);
            if (needsResolver && !hasResolver && r.Resolver.Length == 0)
                Err("v.routeNoResolver", path, label);

            CheckPorts(r.FromPorts, r.FromPortRanges, path, label, "v.routePortRange", Err);
            CheckPorts(r.ToPorts, r.ToPortRanges, path, label, "v.routePortRange", Err);
            CheckPrefixes(r.FromPrefixes.Concat(r.ToPrefixes).Concat(r.ToMatchedDomainExpectedPrefixes), path, label, Err);
        }

        if (!missingGeoDb)
        {
            if (geoNeeded)
                ReportIfPathMissing(cfg.Router.GeoLite2CountryDbPath, "router", Err, pathBase);
            else
                ReportIfPathMissing(cfg.Router.GeoLite2CountryDbPath, "router", Warn, pathBase);
        }

        if (cfg.Stats.Enabled)
            Warn("v.statsObsolete", "stats");

        // ------------------------------------------------------------------
        // API
        // ------------------------------------------------------------------
        if (cfg.Api.Enabled)
        {
            if (cfg.Api.Listeners.Count == 0)
                Err("v.apiNoListeners", "api.listeners");
            for (var i = 0; i < cfg.Api.Listeners.Count; i++)
            {
                var l = cfg.Api.Listeners[i];
                if (l.Network is not ("tcp" or "tcp4"))
                    Err("v.listenerNetwork", $"api.listeners[{i}]", "API", l.Network);
                if (string.IsNullOrWhiteSpace(l.Address))
                    Err("v.listenerAddressEmpty", $"api.listeners[{i}]", "API");
                else
                {
                    TrackListenerAddress(tcpAddresses, l.Address, l.ReusePort, $"api.listeners[{i}]", Err);
                    if (!IsLoopbackListener(l.Address))
                    {
                        if (string.IsNullOrWhiteSpace(cfg.Api.SecretPath))
                            Err("v.apiRemoteNoSecret", $"api.listeners[{i}]", l.Address);
                        if (!l.EnableTls)
                            Warn("v.apiRemoteNoTls", $"api.listeners[{i}]", l.Address);
                    }
                }
                if (l.EnableTls)
                {
                    if (string.IsNullOrWhiteSpace(l.CertList))
                        Err("v.apiCertMissing", $"api.listeners[{i}]", i + 1);
                    else if (!certNames.Contains(l.CertList))
                        Err("v.apiUnknownCert", $"api.listeners[{i}]", i + 1, l.CertList);
                }
                if (l.ClientCas.Length > 0 && !poolNames.Contains(l.ClientCas))
                    Err("v.unknownPool", $"api.listeners[{i}]", $"API #{i + 1}", l.ClientCas);
            }
        }

        // ------------------------------------------------------------------
        // Certificates
        // ------------------------------------------------------------------
        foreach (var cl in cfg.Certs.CertLists)
        {
            if (string.IsNullOrWhiteSpace(cl.Name))
                continue;
            if (cl.Certs.Count == 0)
                Err("v.certEmpty", "certs.certLists", cl.Name);
            foreach (var cert in cl.Certs)
            {
                if (cert.CertPath.Length == 0 || cert.KeyPath.Length == 0)
                    Err("v.certPathEmpty", "certs.certLists", cl.Name);
                else
                {
                    ReportIfPathMissing(cert.CertPath, "certs", Warn, pathBase);
                    ReportIfPathMissing(cert.KeyPath, "certs", Warn, pathBase);
                }
            }
        }
        foreach (var pool in cfg.Certs.X509CertPools)
        {
            if (string.IsNullOrWhiteSpace(pool.Name))
                continue;
            if (pool.CertPaths.Count == 0)
                Err("v.poolEmpty", "certs.x509CertPools", pool.Name);
        }

        return issues;
    }

    private static bool IsLoopbackListener(string address)
    {
        var host = address.Trim();
        if (host.StartsWith('['))
        {
            var end = host.IndexOf(']');
            if (end < 0)
                return false;
            host = host[1..end];
        }
        else
        {
            var colon = host.LastIndexOf(':');
            if (colon >= 0)
                host = host[..colon];
        }

        if (host.Length == 0)
            return false; // ":8081" binds every interface
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        return IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip);
    }

    private static readonly string[] TcpNetworks = ["tcp", "tcp4", "tcp6"];
    private static readonly string[] UdpNetworks = ["udp", "udp4", "udp6"];

    private static bool IsValidGroupPolicy(string policy) =>
        policy is "round-robin" or "random" or "availability" or "latency" or "min-max-latency";

    private static void TrackListenerAddress(
        Dictionary<string, bool> addresses, string address, bool reusePort, string path,
        Action<string, string, object?[]> err)
    {
        var key = address.Trim();
        if (key.Length == 0)
            return;
        if (addresses.TryGetValue(key, out var allReusePort))
        {
            if (!allReusePort || !reusePort)
                err("v.listenerDuplicate", path, [key]);
            addresses[key] = allReusePort && reusePort;
        }
        else
        {
            addresses[key] = reusePort;
        }
    }

    private static void CheckListener(string network, string[] allowed, string address, string path, string label,
        Dictionary<string, bool> addresses, bool reusePort, Action<string, string, object?[]> err)
    {
        if (!allowed.Contains(network) && network.Length > 0)
            err("v.listenerNetwork", path, [label, network]);
        if (string.IsNullOrWhiteSpace(address))
            err("v.listenerAddressEmpty", path, [label]);
        else
            TrackListenerAddress(addresses, address, reusePort, path, err);
    }

    private static void CheckPsk(string psk, string protocol, string missingKey, string badLengthKey, string badBase64Key,
        string path, string label, Action<string, string, object?[]> err)
    {
        if (string.IsNullOrWhiteSpace(psk))
        {
            err(missingKey, path, new object?[] { label });
            return;
        }
        var len = PskUtil.DecodedLength(psk);
        var expected = PskUtil.ExpectedKeyLength(protocol);
        if (len < 0)
            err(badBase64Key, path, new object?[] { label });
        else if (len != expected)
            err(badLengthKey, path, new object?[] { label, protocol, expected, len });
    }

    private static void CheckDefaultClient(string value, string path, string network, HashSet<string> clients,
        Action<string, string, object?[]> err)
    {
        if (value.Length == 0)
            return;
        if (value == "reject")
            return;
        if (!clients.Contains(value))
            err("v.defaultClientUnknown", path, new object?[] { network, value });
    }

    private static bool LooksLikeHostPort(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.StartsWith('['))
        {
            var end = trimmed.IndexOf(']');
            if (end <= 1 || trimmed.Length <= end + 2 || trimmed[end + 1] != ':')
                return false;
            var host = trimmed[1..end];
            if (!IPAddress.TryParse(host, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
                return false;
            return int.TryParse(trimmed[(end + 2)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) &&
                   port is > 0 and <= 65535;
        }
        var firstColon = trimmed.IndexOf(':');
        var lastColon = trimmed.LastIndexOf(':');
        if (lastColon <= 0 || firstColon != lastColon)
            return false;
        var hostPart = trimmed[..lastColon];
        if (hostPart.Any(char.IsWhiteSpace))
            return false;
        return int.TryParse(trimmed[(lastColon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var p) &&
               p is > 0 and <= 65535;
    }

    private static void CheckPorts(IEnumerable<int> ports, string ranges, string path, string label, string rangeKey,
        Action<string, string, object?[]> err)
    {
        foreach (var p in ports)
            if (p is < 0 or > 65535)
                err(rangeKey, path, [label, p]);
        if (string.IsNullOrWhiteSpace(ranges))
            return;
        foreach (var chunk in ranges.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = chunk.Split('-');
            if (parts.Length > 2 ||
                !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var a) ||
                a is < 0 or > 65535)
            {
                err(rangeKey, path, [label, chunk]);
                continue;
            }
            if (parts.Length == 2 &&
                (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var b) ||
                 b is < 0 or > 65535 || b < a))
                err(rangeKey, path, [label, chunk]);
        }
    }

    private static void CheckPrefixes(IEnumerable<string> prefixes, string path, string label,
        Action<string, string, object?[]> err)
    {
        foreach (var prefix in prefixes)
            if (!IsPrefix(prefix))
                err("v.prefixInvalid", path, [label, prefix]);
    }

    internal static bool IsPrefix(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var slash = value.IndexOf('/');
        if (slash <= 0 || slash != value.LastIndexOf('/'))
            return false;
        var addrText = value[..slash];
        if (!TryParseStrictIp(addrText, out var addr))
            return false;
        if (!int.TryParse(value[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var bits))
            return false;
        var max = addr.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
        return bits >= 0 && bits <= max;
    }

    internal static bool TryParseStrictIp(string text, out IPAddress address)
    {
        address = IPAddress.None;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        // Reject legacy IPv4 shorthands like "1" or "10.1" that .NET accepts but Go's netip rejects.
        if (!text.Contains(':') && text.Count(c => c == '.') != 3)
            return false;
        if (!IPAddress.TryParse(text, out var parsed))
            return false;
        address = parsed;
        return true;
    }

    private static void WarnIfFileMissing(string path, string location, string name, Action<string, string, object?[]> warn, string baseDirectory)
    {
        var kind = location.Contains("prefix", StringComparison.OrdinalIgnoreCase) ? "prefix" : "domain";
        if (string.IsNullOrWhiteSpace(path))
        {
            warn("v.setFileMissing", location, new object?[] { Localization.Loc.Kind(kind), name, "(empty)" });
            return;
        }
        var full = ResolvePath(path, baseDirectory);
        if (!File.Exists(full))
            warn("v.setFileMissing", location, new object?[] { Localization.Loc.Kind(kind), name, path });
    }

    private static void ReportIfPathMissing(string path, string location, Action<string, string, object?[]> report, string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        var full = ResolvePath(path, baseDirectory);
        if (!File.Exists(full))
            report("v.fileMissing", location, new object?[] { path });
    }

    private static string ResolvePath(string path, string baseDirectory) =>
        Path.IsPathRooted(path) ? path : Path.Combine(baseDirectory, path);
}
