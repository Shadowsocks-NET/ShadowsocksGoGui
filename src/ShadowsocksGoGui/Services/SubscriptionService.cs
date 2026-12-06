using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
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
    public static event EventHandler? Changed;
    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("ShadowsocksGoGui/1.0");
        return c;
    }

    public static IReadOnlyList<SubscriptionInfo> All()
    {
        if (!_loaded) Reload();
        return _subs;
    }

    public static void Reload()
    {
        _loaded = true;
        AppPaths.EnsureCreated();
        try
        {
            if (File.Exists(AppPaths.SubscriptionsFile))
            {
                var wrapper = JsonSerializer.Deserialize<Wrapper>(File.ReadAllText(AppPaths.SubscriptionsFile));
                _subs = wrapper?.Subscriptions ?? new List<SubscriptionInfo>();
            }
        }
        catch
        {
            _subs = new List<SubscriptionInfo>();
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private sealed class Wrapper
    {
        public List<SubscriptionInfo> Subscriptions { get; set; } = new();
    }

    public static void Save()
    {
        AppPaths.EnsureCreated();
        var json = JsonSerializer.Serialize(new Wrapper { Subscriptions = _subs },
            new JsonSerializerOptions { WriteIndented = true });
        // Node passwords are stored as-is, so keep the file private on Unix.
        AtomicFile.WriteAllText(AppPaths.SubscriptionsFile, json);
        AppPaths.RestrictFile(AppPaths.SubscriptionsFile);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static SubscriptionInfo Add(string name, string url)
    {
        var info = new SubscriptionInfo { Name = name.Trim(), Url = url.Trim() };
        _subs.Add(info);
        Save();
        return info;
    }

    public static void Delete(SubscriptionInfo info)
    {
        _subs.RemoveAll(s => s.Id == info.Id);
        Save();
        // Do not leave the removed subscription, including its node passwords, in the
        // previous-version backup.
        AtomicFile.DeleteBackup(AppPaths.SubscriptionsFile);
    }

    public static async Task<(bool Ok, string Message)> UpdateAsync(
        SubscriptionInfo info, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(info.Url))
            return (false, "No subscription URL.");

        try
        {
            progress?.Report("Fetching " + info.Url);
            var text = await Http.GetStringAsync(info.Url, ct);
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
            Save();
            if (nodes.Count == 0)
                return (true, Loc.T("subs.noNodesFound"));
            var summary = Loc.F("subs.updateSummary", nodes.Count, nodes.Count(n => n.Supported));
            if (skipped > 0)
                summary += Loc.F("subs.skippedSuffix", skipped);
            return (true, summary);
        }
        catch (Exception ex)
        {
            info.LastError = ex.Message;
            Save();
            return (false, ex.Message);
        }
    }

    public static (List<SubscriptionNode> Nodes, int Skipped, string? Error) ParseSubscription(string text)
    {
        var nodes = new List<SubscriptionNode>();
        var skipped = 0;
        var trimmed = text.Trim().TrimStart('\uFEFF');
        if (trimmed.Length == 0)
            return (nodes, skipped, "Empty response.");

        // SIP008 JSON is the only supported subscription format. Link lists and
        // base64-encoded node lists are intentionally not imported.
        if (!trimmed.StartsWith('{') && !trimmed.StartsWith('['))
            return (nodes, skipped, Loc.T("subs.onlySip008"));

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            JsonElement servers;
            if (root.ValueKind == JsonValueKind.Array)
                servers = root;
            else if (root.TryGetProperty("servers", out var s))
                servers = s;
            else
                return (nodes, skipped, "Unrecognized JSON subscription.");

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
                nodes.Add(node);
            }
            return (nodes, skipped, null);
        }
        catch (Exception ex)
        {
            return (nodes, skipped, "Invalid JSON: " + ex.Message);
        }
    }

    private static string GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int GetInt(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return 0;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.GetInt32(),
            JsonValueKind.String => int.TryParse(v.GetString(), out var i) ? i : 0,
            _ => 0,
        };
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
            var client = new ClientConfig
            {
                Name = unique,
                Protocol = node.Method,
                Endpoint = node.Endpoint,
                EnableTcp = true,
                DialerTfo = true,
                EnableUdp = true,
                Mtu = 1500,
            };
            if (node.Method is PskUtil.Aes128 or PskUtil.Aes256)
                client.Psk = node.Password;
            cfg.Clients.Add(client);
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
            var client = new ClientConfig
            {
                Name = unique,
                Protocol = node.Method,
                Endpoint = node.Endpoint,
                EnableTcp = true,
                DialerTfo = true,
                EnableUdp = true,
                Mtu = 1500,
            };
            if (node.Method is PskUtil.Aes128 or PskUtil.Aes256)
                client.Psk = node.Password;
            cfg.Clients.Add(client);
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



