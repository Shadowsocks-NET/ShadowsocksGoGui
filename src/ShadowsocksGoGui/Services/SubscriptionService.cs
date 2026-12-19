using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Models;

namespace ShadowsocksGoGui.Services;

public sealed class SubscriptionNode
{
    public string Name { get; set; } = "";
    public string Method { get; set; } = "";
    public string Server { get; set; } = "";
    public int Port { get; set; }
    public string Password { get; set; } = "";
    public List<string> IdentityPsks { get; set; } = new();
    public string PaddingPolicy { get; set; } = "";
    public int DialerFwmark { get; set; }
    public int DialerTrafficClass { get; set; }
    public bool EnableTcp { get; set; } = true;
    public bool DialerTfo { get; set; } = true;
    public bool EnableUdp { get; set; } = true;
    public int Mtu { get; set; } = 1500;
    public bool Supported { get; set; }
    public string Note { get; set; } = "";

    public string Endpoint
    {
        get
        {
            var host = Server.Contains(':') && !Server.StartsWith('[') ? $"[{Server}]" : Server;
            return $"{host}:{Port}";
        }
    }
}

public sealed class SubscriptionInfo
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime? LastUpdated { get; set; }
    public string LastError { get; set; } = "";
    public List<SubscriptionNode> Nodes { get; set; } = new();

    public int SupportedCount => Nodes.Count(n => n.Supported);
}

public static class SubscriptionService
{
    private const long MaxSubscriptionBytes = 16L * 1024 * 1024;
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private static List<SubscriptionInfo> _subs = new();
    private static bool _loaded;
    private static string _loadError = "";
    private static string _saveError = "";
    public static event EventHandler? Changed;

    /// <summary>Set when the existing file could not be read; writes are blocked until it is repaired.</summary>
    public static string LoadError
    {
        get { lock (Gate) return _loadError; }
    }

    /// <summary>Last write error; unlike <see cref="LoadError"/>, writes may be retried.</summary>
    public static string SaveError
    {
        get { lock (Gate) return _saveError; }
    }

    public static bool IsReadOnly
    {
        get { lock (Gate) return _loadError.Length > 0; }
    }

    private static void EnsureLoaded()
    {
        bool needsLoad;
        lock (Gate)
            needsLoad = !_loaded;
        if (needsLoad)
            Reload();
    }

    public static IReadOnlyList<SubscriptionInfo> All()
    {
        EnsureLoaded();
        lock (Gate)
            return _subs.ToArray();
    }

    public static void Reload()
    {
        var loadedSubs = new List<SubscriptionInfo>();
        var loadError = "";
        try
        {
            AppPaths.EnsureCreated();
            if (File.Exists(AppPaths.SubscriptionsFile))
            {
                var unprotected = ProtectedFile.Unprotect(File.ReadAllText(AppPaths.SubscriptionsFile));
                if (!unprotected.Success)
                {
                    loadError = Loc.T("subs.storageUnreadable") + " " + unprotected.Error;
                }
                else
                {
                    var wrapper = JsonSerializer.Deserialize<Wrapper>(unprotected.Text);
                    loadedSubs = wrapper?.Subscriptions ?? new List<SubscriptionInfo>();
                }
            }
        }
        catch (Exception ex)
        {
            loadError = Loc.T("subs.storageUnreadable") + " " + ex.Message;
        }

        lock (Gate)
        {
            _subs = loadedSubs;
            _loadError = loadError;
            _saveError = "";
            _loaded = true;
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private sealed class Wrapper
    {
        public List<SubscriptionInfo> Subscriptions { get; set; } = new();
    }

    /// <summary>Persists the current list. Returns false without touching the file when that is unsafe.</summary>
    public static bool Save()
    {
        EnsureLoaded();
        string json;
        lock (Gate)
        {
            _saveError = "";
            if (_loadError.Length > 0)
            {
                _saveError = Loc.T("subs.storageReadOnly");
                return false;
            }
            json = JsonSerializer.Serialize(new Wrapper { Subscriptions = _subs }, WriteOptions);
        }

        try
        {
            AppPaths.EnsureCreated();
            var protectedText = ProtectedFile.Protect(json);
            if (!protectedText.Success)
            {
                lock (Gate)
                    _saveError = Loc.T("subs.storageWriteFailed") + " " + protectedText.Error;
                return false;
            }

            AtomicFile.WriteAllText(AppPaths.SubscriptionsFile, protectedText.Text);
            AppPaths.RestrictFile(AppPaths.SubscriptionsFile);
            // The previous version is a second plaintext copy of every URL and PSK.
            AtomicFile.DeleteBackup(AppPaths.SubscriptionsFile);
            Changed?.Invoke(null, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            lock (Gate)
                _saveError = Loc.T("subs.storageWriteFailed") + " " + ex.Message;
            return false;
        }
    }

    public static SubscriptionInfo? Add(string name, string url)
    {
        EnsureLoaded();
        var info = new SubscriptionInfo { Name = name.Trim(), Url = url.Trim() };
        lock (Gate)
        {
            if (_loadError.Length > 0)
            {
                _saveError = Loc.T("subs.storageReadOnly");
                return null;
            }
            _subs.Add(info);
        }

        if (Save())
            return info;

        lock (Gate)
            _subs.Remove(info);
        return null;
    }

    public static bool Delete(SubscriptionInfo info)
    {
        EnsureLoaded();
        SubscriptionInfo? removed = null;
        int index;
        lock (Gate)
        {
            if (_loadError.Length > 0)
            {
                _saveError = Loc.T("subs.storageReadOnly");
                return false;
            }

            index = _subs.FindIndex(s => s.Id == info.Id);
            if (index < 0)
                return true;

            removed = _subs[index];
            _subs.RemoveAt(index);
        }

        if (Save())
            return true;

        lock (Gate)
        {
            var insertAt = Math.Min(index, _subs.Count);
            _subs.Insert(insertAt, removed);
        }
        return false;
    }

    public static async Task<(bool Ok, string Message)> UpdateAsync(
        SubscriptionInfo info, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        EnsureLoaded();
        if (IsReadOnly)
            return (false, LoadError);
        if (string.IsNullOrWhiteSpace(info.Url))
            return (false, "No subscription URL.");
        if (!SafeHttp.TryParseHttps(info.Url, out _, out _))
        {
            info.LastError = Loc.T("subs.httpsOnly");
            Save();
            return (false, info.LastError);
        }

        try
        {
            progress?.Report(Loc.F("subs.fetchingHost", SafeHttp.DescribeHost(info.Url)));
            var text = await SafeHttp.GetStringAsync(info.Url, ct, MaxSubscriptionBytes);
            var (nodes, skipped, error) = ParseSubscription(text);
            if (error is not null)
            {
                info.LastError = error;
                Save();
                return (false, error);
            }

            var prevNodes = info.Nodes;
            var prevUpdated = info.LastUpdated;
            var prevError = info.LastError;
            lock (Gate)
            {
                info.Nodes = nodes;
                info.LastUpdated = DateTime.Now;
                info.LastError = "";
            }
            if (!Save())
            {
                lock (Gate)
                {
                    info.Nodes = prevNodes;
                    info.LastUpdated = prevUpdated;
                    info.LastError = prevError;
                }
                return (false, SaveError);
            }
            if (nodes.Count == 0)
                return (true, Loc.T("subs.noNodesFound"));
            var summary = Loc.F("subs.updateSummary", nodes.Count, nodes.Count(n => n.Supported));
            if (skipped > 0)
                summary += Loc.F("subs.skippedSuffix", skipped);
            return (true, summary);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var scrubbed = PrivacyText.Scrub(info.Url, ex.Message);
            info.LastError = scrubbed;
            Save();
            return (false, scrubbed);
        }
    }

    public static (List<SubscriptionNode> Nodes, int Skipped, string? Error) ParseSubscription(string text)
    {
        var nodes = new List<SubscriptionNode>();
        var skipped = 0;
        var trimmed = text.TrimStart('\uFEFF').Trim();
        if (trimmed.Length == 0)
            return (nodes, skipped, "Empty response.");

        // SIP008 JSON and Shadowsocks Go client configs are supported. Link lists and
        // base64-encoded node lists are intentionally not imported.
        if (!trimmed.StartsWith('{') && !trimmed.StartsWith('['))
            return (nodes, skipped, Loc.T("subs.unsupportedFormat"));

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
                return ParseSip008(root);

            if (root.ValueKind == JsonValueKind.Object)
            {
                var hasServers = root.TryGetProperty("servers", out var servers) && servers.ValueKind == JsonValueKind.Array;
                var hasClients = root.TryGetProperty("clients", out var clients) && clients.ValueKind == JsonValueKind.Array;

                // Full shadowsocks-go configs contain both inbound "servers" and outbound "clients".
                // Prefer "clients" when present unless "servers" explicitly contains SIP008 entries.
                if (hasClients && (!hasServers || !LooksLikeSip008Servers(servers)))
                    return ParseShadowsocksGoClients(clients);
                if (hasServers)
                    return ParseSip008(servers);
            }

            return (nodes, skipped, "Unrecognized JSON subscription.");
        }
        catch (Exception ex)
        {
            return (nodes, skipped, "Invalid JSON: " + ex.Message);
        }
    }

    private static bool LooksLikeSip008Servers(JsonElement servers)
    {
        foreach (var e in servers.EnumerateArray())
        {
            if (e.ValueKind == JsonValueKind.Object &&
                (e.TryGetProperty("server_port", out _) || e.TryGetProperty("method", out _)))
                return true;
        }
        return false;
    }

    private static (List<SubscriptionNode> Nodes, int Skipped, string? Error) ParseSip008(JsonElement servers)
    {
        var nodes = new List<SubscriptionNode>();
        var skipped = 0;
        if (servers.ValueKind != JsonValueKind.Array)
            return (nodes, skipped, "Invalid SIP008 servers list.");

        foreach (var e in servers.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object)
            {
                skipped++;
                continue;
            }
            var method = GetString(e, "method");
            var server = GetString(e, "server");
            var port = GetInt(e, "server_port");
            var password = GetString(e, "password");
            var remarks = GetString(e, "remarks");
            if (remarks.Length == 0) remarks = GetString(e, "name");
            var plugin = GetString(e, "plugin");
            var node = BuildNode(remarks, method, server, port, password, allowColonIdentityPsks: true);
            if (node is null)
            {
                skipped++;
                continue;
            }
            if (plugin.Length > 0)
            {
                node.Supported = false;
                node.Note = "Plugin " + plugin + " is not supported by shadowsocks-go.";
            }
            if (!node.Supported)
            {
                // Unsupported nodes can never be dialed; do not keep their keys around.
                node.Password = "";
                node.IdentityPsks.Clear();
            }
            nodes.Add(node);
        }
        return (nodes, skipped, null);
    }

    /// <summary>Parses the client list emitted by shadowsocks-uri-generator's ss-go endpoint.</summary>
    private static (List<SubscriptionNode> Nodes, int Skipped, string? Error) ParseShadowsocksGoClients(
        JsonElement clients)
    {
        var nodes = new List<SubscriptionNode>();
        var skipped = 0;
        if (clients.ValueKind != JsonValueKind.Array)
            return (nodes, skipped, "Invalid shadowsocks-go clients list.");

        foreach (var e in clients.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object)
            {
                skipped++;
                continue;
            }
            var protocol = GetString(e, "protocol");
            if (protocol.Equals("direct", StringComparison.OrdinalIgnoreCase))
                continue;

            var endpoint = GetString(e, "endpoint");
            if (endpoint.Length == 0)
                endpoint = GetString(e, "tcpAddress");
            if (endpoint.Length == 0)
                endpoint = GetString(e, "udpAddress");

            if (!TryParseEndpoint(endpoint, out var host, out var port))
            {
                skipped++;
                continue;
            }

            var node = BuildNode(GetString(e, "name"), protocol, host, port, GetString(e, "psk"), allowColonIdentityPsks: false);
            if (node is null)
            {
                skipped++;
                continue;
            }

            // shadowsocks-go marshals with omitzero: absent booleans mean false.
            // If neither enableTCP nor enableUDP was specified, default to TCP enabled.
            var hasTcp = e.TryGetProperty("enableTCP", out _);
            var hasUdp = e.TryGetProperty("enableUDP", out _);
            node.EnableTcp = GetBool(e, "enableTCP", !hasTcp && !hasUdp);
            node.DialerTfo = GetBool(e, "dialerTFO", false);
            node.EnableUdp = GetBool(e, "enableUDP", false);

            var mtu = GetInt(e, "mtu", 1500);
            node.Mtu = mtu >= 1280 ? mtu : 1500;
            node.DialerFwmark = GetInt(e, "dialerFwmark");
            node.DialerTrafficClass = GetInt(e, "dialerTrafficClass");
            var paddingPolicy = GetString(e, "paddingPolicy");
            node.PaddingPolicy = paddingPolicy is "" or "PadPlainDNS" or "PadAll" or "NoPadding" ? paddingPolicy : "";
            node.IdentityPsks = GetStringArray(e, "iPSKs");

            if (node.IdentityPsks.Count > 0 &&
                (node.Method == PskUtil.Aes128 || node.Method == PskUtil.Aes256))
            {
                var expected = PskUtil.ExpectedKeyLength(node.Method);
                if (node.IdentityPsks.Any(ipsk => PskUtil.DecodedLength(ipsk) != expected))
                {
                    node.Supported = false;
                    node.Note = $"Every identity PSK must be base64 of {expected} bytes.";
                }
            }

            if (!node.Supported)
            {
                // Legacy/unsupported methods never reach a profile; drop their secrets.
                node.Password = "";
                node.IdentityPsks.Clear();
            }

            nodes.Add(node);
        }
        return (nodes, skipped, null);
    }

    private static string GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int GetInt(JsonElement e, string name, int fallback = 0)
    {
        if (!e.TryGetProperty(name, out var v)) return fallback;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetInt32(out var n) ? n : fallback,
            JsonValueKind.String => int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : fallback,
            _ => fallback,
        };
    }

    private static bool GetBool(JsonElement e, string name, bool fallback)
    {
        if (!e.TryGetProperty(name, out var v)) return fallback;
        if (v.ValueKind == JsonValueKind.True) return true;
        if (v.ValueKind == JsonValueKind.False) return false;
        if (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out var b)) return b;
        return fallback;
    }

    private static List<string> GetStringArray(JsonElement e, string name)
    {
        var values = new List<string>();
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array)
            return values;
        foreach (var item in v.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                continue;
            var value = item.GetString();
            if (!string.IsNullOrEmpty(value))
                values.Add(value);
        }
        return values;
    }

    private static bool TryParseEndpoint(string endpoint, out string host, out int port)
    {
        host = "";
        port = 0;
        endpoint = endpoint.Trim();
        if (endpoint.Length == 0)
            return false;

        string hostPort;
        if (endpoint.StartsWith('['))
        {
            var end = endpoint.IndexOf(']');
            if (end <= 1)
                return false;
            host = endpoint[1..end];
            var rest = endpoint[(end + 1)..];
            if (!rest.StartsWith(':'))
                return false;
            hostPort = rest[1..];
        }
        else
        {
            var firstColon = endpoint.IndexOf(':');
            var lastColon = endpoint.LastIndexOf(':');
            if (lastColon <= 0 || firstColon != lastColon)
                return false;
            host = endpoint[..lastColon];
            hostPort = endpoint[(lastColon + 1)..];
        }

        return int.TryParse(hostPort, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is > 0 and <= 65535;
    }

    private static SubscriptionNode? BuildNode(
        string name, string method, string server, int port, string password, bool allowColonIdentityPsks)
    {
        var cleanServer = server.Trim().Trim('[', ']');
        if (cleanServer.Length == 0 || port is <= 0 or > 65535 || method.Length == 0)
            return null;

        method = method.ToLowerInvariant();
        var node = new SubscriptionNode
        {
            Name = name.Length > 0 ? name : $"{cleanServer}:{port}",
            Method = method,
            Server = cleanServer,
            Port = port,
            Password = password,
        };

        if (method is PskUtil.Aes128 or PskUtil.Aes256)
        {
            var expected = PskUtil.ExpectedKeyLength(method);
            var parts = allowColonIdentityPsks && password.Contains(':')
                ? password.Split(':')
                : [password];

            var userPsk = parts[^1];
            var len = PskUtil.DecodedLength(userPsk);
            var allIdentityValid = true;
            if (parts.Length > 1)
            {
                for (var i = 0; i < parts.Length - 1; i++)
                {
                    if (PskUtil.DecodedLength(parts[i]) != expected)
                    {
                        allIdentityValid = false;
                        break;
                    }
                    node.IdentityPsks.Add(parts[i]);
                }
                node.Password = userPsk;
            }

            node.Supported = allIdentityValid && len == expected;
            if (!node.Supported)
            {
                node.Note = !allIdentityValid
                    ? $"Every identity PSK must be base64 of {expected} bytes."
                    : $"PSK must be base64 of {expected} bytes (got {(len < 0 ? "invalid base64" : len + " bytes")}).";
            }
        }
        else if (method is "none" or "plain")
        {
            node.Supported = true;
        }
        else
        {
            node.Supported = false;
            node.Note = $"shadowsocks-go implements Shadowsocks 2022 only; '{method}' is a legacy method.";
        }

        return node;
    }

    // -----------------------------------------------------------------------
    // Nodes -> clients / profiles
    // -----------------------------------------------------------------------

    public static List<string> AddNodesToProfile(string profileName, IEnumerable<SubscriptionNode> nodes, bool createGroup)
    {
        var cfg = ProfileStore.Load(profileName);
        var addedClients = new List<ClientConfig>();
        foreach (var node in nodes.Where(n => n.Supported))
        {
            var unique = UniqueClientName(cfg, node.Name.Length > 0 ? node.Name : node.Server);
            var client = CreateClientFromNode(node, unique);
            cfg.Clients.Add(client);
            addedClients.Add(client);
        }

        if (addedClients.Count > 0 && createGroup)
        {
            var groupName = UniqueGroupName(cfg, "group");
            var group = new ClientGroupConfig { Name = groupName };
            foreach (var client in addedClients)
            {
                if (client.EnableTcp)
                    group.Tcp.Clients.Add(client.Name);
                if (client.EnableUdp)
                    group.Udp.Clients.Add(client.Name);
            }
            if (group.Tcp.Clients.Count > 0 || group.Udp.Clients.Count > 0)
            {
                cfg.ClientGroups.Add(group);
                if (group.Tcp.Clients.Count > 0)
                    cfg.Router.DefaultTcpClientName = groupName;
                if (group.Udp.Clients.Count > 0)
                    cfg.Router.DefaultUdpClientName = groupName;
            }
        }
        else if (addedClients.Count == 1)
        {
            if (addedClients[0].EnableTcp)
                cfg.Router.DefaultTcpClientName = addedClients[0].Name;
            if (addedClients[0].EnableUdp)
                cfg.Router.DefaultUdpClientName = addedClients[0].Name;
        }

        ProfileStore.Save(profileName, cfg);
        return addedClients.Select(c => c.Name).ToList();
    }

    private static ClientConfig CreateClientFromNode(SubscriptionNode node, string name)
    {
        var client = new ClientConfig
        {
            Name = name,
            Protocol = node.Method,
            Endpoint = node.Endpoint,
            EnableTcp = node.EnableTcp,
            DialerTfo = node.DialerTfo,
            EnableUdp = node.EnableUdp,
            Mtu = node.Mtu >= 1280 ? node.Mtu : 1500,
            DialerFwmark = node.DialerFwmark,
            DialerTrafficClass = node.DialerTrafficClass,
            PaddingPolicy = node.PaddingPolicy,
        };
        if (node.Method is PskUtil.Aes128 or PskUtil.Aes256)
            client.Psk = node.Password;
        foreach (var ipsk in node.IdentityPsks)
            client.IPsks.Add(ipsk);
        return client;
    }

    public static string CreateProfileFromSubscription(SubscriptionInfo sub, string profileName)
    {
        using var _ = CfgObject.SuppressAnyChanged();
        var cfg = new ConfigFile();
        var socks = new ServerConfig { Name = "socks5", Protocol = "socks5", Mtu = 1500 };
        socks.TcpListeners.Add(new TcpListenerConfig { Network = "tcp", Address = "127.0.0.1:1080", FastOpen = true });
        socks.UdpListeners.Add(new UdpListenerConfig { Network = "udp", Address = "127.0.0.1:1080" });
        cfg.Servers.Add(socks);
        cfg.Api.Enabled = true;
        cfg.Api.Listeners.Add(new ApiListenerConfig { Network = "tcp", Address = "127.0.0.1:8081" });
        cfg.Dns.Add(new ResolverConfig { Name = "system", Type = "system" });

        var usable = sub.Nodes.Where(n => n.Supported).ToList();
        foreach (var node in usable)
        {
            var unique = UniqueClientName(cfg, node.Name.Length > 0 ? node.Name : node.Server);
            cfg.Clients.Add(CreateClientFromNode(node, unique));
        }

        if (cfg.Clients.Count == 0)
        {
            cfg.Clients.Add(new ClientConfig
            {
                Name = "direct",
                Protocol = "direct",
                EnableTcp = true,
                EnableUdp = true,
                Mtu = 1500,
            });
        }

        if (cfg.Clients.Count == 1)
        {
            if (cfg.Clients[0].EnableTcp)
                cfg.Router.DefaultTcpClientName = cfg.Clients[0].Name;
            if (cfg.Clients[0].EnableUdp)
                cfg.Router.DefaultUdpClientName = cfg.Clients[0].Name;
        }
        else
        {
            var group = new ClientGroupConfig { Name = UniqueGroupName(cfg, "group") };
            foreach (var c in cfg.Clients)
            {
                if (c.EnableTcp)
                    group.Tcp.Clients.Add(c.Name);
                if (c.EnableUdp)
                    group.Udp.Clients.Add(c.Name);
            }
            if (group.Tcp.Clients.Count > 0 || group.Udp.Clients.Count > 0)
            {
                cfg.ClientGroups.Add(group);
                if (group.Tcp.Clients.Count > 0)
                    cfg.Router.DefaultTcpClientName = group.Name;
                if (group.Udp.Clients.Count > 0)
                    cfg.Router.DefaultUdpClientName = group.Name;
            }
        }

        var uniqueProfile = ProfileStore.UniqueName(profileName);
        ProfileStore.Save(uniqueProfile, cfg);
        return uniqueProfile;
    }

    public static string UniqueClientName(ConfigFile cfg, string baseName)
    {
        var baseClean = Regex.Replace(baseName.Trim(), @"\s+", " ");
        if (baseClean.Length == 0 || string.Equals(baseClean, "reject", StringComparison.OrdinalIgnoreCase))
            baseClean = "node";
        var existing = CollectClientAndGroupNames(cfg);
        var name = baseClean;
        for (var i = 2; existing.Contains(name); i++)
            name = $"{baseClean} ({i})";
        return name;
    }

    private static string UniqueGroupName(ConfigFile cfg, string baseName)
    {
        var baseClean = string.IsNullOrWhiteSpace(baseName) || string.Equals(baseName.Trim(), "reject", StringComparison.OrdinalIgnoreCase)
            ? "group"
            : baseName.Trim();
        var existing = CollectClientAndGroupNames(cfg);
        var name = baseClean;
        for (var i = 2; existing.Contains(name); i++)
            name = $"{baseClean} ({i})";
        return name;
    }

    private static HashSet<string> CollectClientAndGroupNames(ConfigFile cfg)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "reject" };
        foreach (var c in cfg.Clients)
            set.Add(c.Name);
        foreach (var g in cfg.ClientGroups)
            set.Add(g.Name);
        return set;
    }
}



