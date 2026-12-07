using System;
using System.Collections.Generic;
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
    private static List<SubscriptionInfo> _subs = new();
    private static bool _loaded;
    private static string _loadError = "";
    private static string _saveError = "";
    public static event EventHandler? Changed;

    /// <summary>Set when the existing file could not be read; writes are blocked until it is repaired.</summary>
    public static string LoadError => _loadError;

    /// <summary>Last write error; unlike <see cref="LoadError"/>, writes may be retried.</summary>
    public static string SaveError => _saveError;

    public static bool IsReadOnly => _loadError.Length > 0;

    public static IReadOnlyList<SubscriptionInfo> All()
    {
        if (!_loaded) Reload();
        return _subs;
    }

    public static void Reload()
    {
        _loaded = true;
        _loadError = "";
        _saveError = "";
        try
        {
            AppPaths.EnsureCreated();
            if (File.Exists(AppPaths.SubscriptionsFile))
            {
                var unprotected = ProtectedFile.Unprotect(File.ReadAllText(AppPaths.SubscriptionsFile));
                if (!unprotected.Success)
                {
                    _loadError = Loc.T("subs.storageUnreadable") + " " + unprotected.Error;
                    _subs = new List<SubscriptionInfo>();
                }
                else
                {
                    var wrapper = JsonSerializer.Deserialize<Wrapper>(unprotected.Text);
                    _subs = wrapper?.Subscriptions ?? new List<SubscriptionInfo>();
                }
            }
            else
            {
                _subs = new List<SubscriptionInfo>();
            }
        }
        catch (Exception ex)
        {
            _loadError = Loc.T("subs.storageUnreadable") + " " + ex.Message;
            _subs = new List<SubscriptionInfo>();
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
        _saveError = "";
        if (IsReadOnly)
        {
            _saveError = Loc.T("subs.storageReadOnly");
            return false;
        }

        try
        {
            AppPaths.EnsureCreated();
            var json = JsonSerializer.Serialize(new Wrapper { Subscriptions = _subs },
                new JsonSerializerOptions { WriteIndented = true });
            var protectedText = ProtectedFile.Protect(json);
            if (!protectedText.Success)
            {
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
            _saveError = Loc.T("subs.storageWriteFailed") + " " + ex.Message;
            return false;
        }
    }

    public static SubscriptionInfo? Add(string name, string url)
    {
        if (IsReadOnly)
        {
            _saveError = Loc.T("subs.storageReadOnly");
            return null;
        }

        var info = new SubscriptionInfo { Name = name.Trim(), Url = url.Trim() };
        _subs.Add(info);
        if (Save())
            return info;

        _subs.Remove(info);
        return null;
    }

    public static bool Delete(SubscriptionInfo info)
    {
        if (IsReadOnly)
        {
            _saveError = Loc.T("subs.storageReadOnly");
            return false;
        }

        var index = _subs.FindIndex(s => s.Id == info.Id);
        if (index < 0)
            return true;

        var removed = _subs[index];
        _subs.RemoveAt(index);
        if (Save())
            return true;

        _subs.Insert(index, removed);
        return false;
    }

    public static async Task<(bool Ok, string Message)> UpdateAsync(
        SubscriptionInfo info, IProgress<string>? progress = null, CancellationToken ct = default)
    {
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
            var text = await SafeHttp.GetStringAsync(info.Url, ct);
            var (nodes, skipped, error) = ParseSubscription(text);
            if (error is not null)
            {
                info.LastError = error;
                Save();
                return (false, error);
            }

            info.Nodes = nodes;
            info.LastUpdated = DateTime.Now;
            info.LastError = "";
            if (!Save())
                return (false, SaveError);
            if (nodes.Count == 0)
                return (true, Loc.T("subs.noNodesFound"));
            var summary = Loc.F("subs.updateSummary", nodes.Count, nodes.Count(n => n.Supported));
            if (skipped > 0)
                summary += Loc.F("subs.skippedSuffix", skipped);
            return (true, summary);
        }
        catch (Exception ex)
        {
            info.LastError = PrivacyText.Scrub(info.Url, ex.Message);
            Save();
            return (false, info.LastError);
        }
    }

    public static (List<SubscriptionNode> Nodes, int Skipped, string? Error) ParseSubscription(string text)
    {
        var nodes = new List<SubscriptionNode>();
        var skipped = 0;
        var trimmed = text.Trim().TrimStart('\uFEFF');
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
                if (root.TryGetProperty("servers", out var servers))
                    return ParseSip008(servers);
                if (root.TryGetProperty("clients", out var clients))
                    return ParseShadowsocksGoClients(clients);
            }

            return (nodes, skipped, "Unrecognized JSON subscription.");
        }
        catch (Exception ex)
        {
            return (nodes, skipped, "Invalid JSON: " + ex.Message);
        }
    }

    private static (List<SubscriptionNode> Nodes, int Skipped, string? Error) ParseSip008(JsonElement servers)
    {
        var nodes = new List<SubscriptionNode>();
        var skipped = 0;
        foreach (var e in servers.EnumerateArray())
        {
            var method = GetString(e, "method");
            var server = GetString(e, "server");
            var port = GetInt(e, "server_port");
            var password = GetString(e, "password");
            var remarks = GetString(e, "remarks");
            if (remarks.Length == 0) remarks = GetString(e, "name");
            var plugin = GetString(e, "plugin");
            var node = BuildNode(remarks, method, server, port, password);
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
        foreach (var e in clients.EnumerateArray())
        {
            var protocol = GetString(e, "protocol");
            if (protocol.Equals("direct", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!TryParseEndpoint(GetString(e, "endpoint"), out var host, out var port))
            {
                skipped++;
                continue;
            }

            var node = BuildNode(GetString(e, "name"), protocol, host, port, GetString(e, "psk"));
            if (node is null)
            {
                skipped++;
                continue;
            }

            node.EnableTcp = GetBool(e, "enableTCP", true);
            node.DialerTfo = GetBool(e, "dialerTFO", true);
            node.EnableUdp = GetBool(e, "enableUDP", true);
            node.Mtu = GetInt(e, "mtu", 1500);
            node.DialerFwmark = GetInt(e, "dialerFwmark");
            node.DialerTrafficClass = GetInt(e, "dialerTrafficClass");
            node.PaddingPolicy = GetString(e, "paddingPolicy");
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
            JsonValueKind.Number => v.GetInt32(),
            JsonValueKind.String => int.TryParse(v.GetString(), out var i) ? i : fallback,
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
            var colon = endpoint.LastIndexOf(':');
            if (colon <= 0)
                return false;
            host = endpoint[..colon];
            hostPort = endpoint[(colon + 1)..];
        }

        return int.TryParse(hostPort, out port) && port is > 0 and <= 65535;
    }

    private static SubscriptionNode? BuildNode(string name, string method, string server, int port, string password)
    {
        if (server.Length == 0 || port <= 0 || method.Length == 0)
            return null;

        method = method.ToLowerInvariant();
        var node = new SubscriptionNode
        {
            Name = name.Length > 0 ? name : $"{server}:{port}",
            Method = method,
            Server = server.Trim('[', ']'),
            Port = port,
            Password = password,
        };

        if (method is PskUtil.Aes128 or PskUtil.Aes256)
        {
            var len = PskUtil.DecodedLength(password);
            var expected = PskUtil.ExpectedKeyLength(method);
            node.Supported = len == expected;
            if (!node.Supported)
                node.Note = $"PSK must be base64 of {expected} bytes (got {(len < 0 ? "invalid base64" : len + " bytes")}).";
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
        var added = new List<string>();
        foreach (var node in nodes.Where(n => n.Supported))
        {
            var unique = UniqueClientName(cfg, node.Name.Length > 0 ? node.Name : node.Server);
            cfg.Clients.Add(CreateClientFromNode(node, unique));
            added.Add(unique);
        }

        if (added.Count > 0 && createGroup)
        {
            var groupName = UniqueGroupName(cfg, "group");
            var group = new ClientGroupConfig { Name = groupName };
            group.Tcp.Policy = "round-robin";
            group.Udp.Policy = "round-robin";
            foreach (var name in added)
            {
                group.Tcp.Clients.Add(name);
                group.Udp.Clients.Add(name);
            }
            cfg.ClientGroups.Add(group);
            cfg.Router.DefaultTcpClientName = groupName;
            cfg.Router.DefaultUdpClientName = groupName;
        }
        else if (added.Count == 1)
        {
            cfg.Router.DefaultTcpClientName = added[0];
            cfg.Router.DefaultUdpClientName = added[0];
        }

        ProfileStore.Save(profileName, cfg);
        return added;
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
            Mtu = node.Mtu > 0 ? node.Mtu : 1500,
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

        string defaultClient;
        if (cfg.Clients.Count == 1)
        {
            defaultClient = cfg.Clients[0].Name;
        }
        else
        {
            var group = new ClientGroupConfig { Name = "group" };
            group.Tcp.Policy = "round-robin";
            group.Udp.Policy = "round-robin";
            foreach (var c in cfg.Clients)
            {
                group.Tcp.Clients.Add(c.Name);
                group.Udp.Clients.Add(c.Name);
            }
            cfg.ClientGroups.Add(group);
            defaultClient = group.Name;
        }

        cfg.Router.DefaultTcpClientName = defaultClient;
        cfg.Router.DefaultUdpClientName = defaultClient;

        var uniqueProfile = ProfileStore.UniqueName(profileName);
        ProfileStore.Save(uniqueProfile, cfg);
        return uniqueProfile;
    }

    public static string UniqueClientName(ConfigFile cfg, string baseName)
    {
        var baseClean = Regex.Replace(baseName.Trim(), @"\s+", " ");
        if (baseClean.Length == 0) baseClean = "node";
        var existing = cfg.Clients.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = baseClean;
        for (var i = 2; existing.Contains(name); i++)
            name = $"{baseClean} ({i})";
        return name;
    }

    private static string UniqueGroupName(ConfigFile cfg, string baseName)
    {
        var existing = cfg.ClientGroups.Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = baseName;
        for (var i = 2; existing.Contains(name); i++)
            name = $"{baseName} ({i})";
        return name;
    }
}



