using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using ShadowsocksGoGui.Models;

namespace ShadowsocksGoGui.Services;

public enum ProfileTemplate
{
    Socks5Proxy,
    ShadowsocksClient,
    ShadowsocksServer,
}

public sealed class ProfileSummary
{
    public string Name { get; init; } = "";
    public string FilePath { get; init; } = "";
    public DateTime Modified { get; init; }
    public int Servers { get; init; }
    public int Clients { get; init; }
    public int Routes { get; init; }
    public int ApiListeners { get; init; }
    public string? Error { get; init; }
    public bool IsBroken => Error is not null;
}

/// <summary>Each profile is exactly one shadowsocks-go JSON configuration file under <see cref="AppPaths.ProfilesDir"/>.</summary>
public static class ProfileStore
{
    public static string PathFor(string name) =>
        Path.Combine(AppPaths.ProfilesDir, AppPaths.SanitizeFileName(name) + ".json");

    private readonly record struct CachedSummary(long Length, DateTime LastWriteUtc, ProfileSummary Summary);

    private static readonly ConcurrentDictionary<string, CachedSummary> SummaryCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonDocumentOptions SummaryDocOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static IReadOnlyList<ProfileSummary> List()
    {
        AppPaths.EnsureCreated();
        var list = new List<ProfileSummary>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(AppPaths.ProfilesDir, "*.json"))
        {
            seen.Add(file);
            var name = Path.GetFileNameWithoutExtension(file);
            DateTime modified;
            DateTime lastWriteUtc;
            long length;
            try
            {
                var info = new FileInfo(file);
                modified = info.LastWriteTime;
                lastWriteUtc = info.LastWriteTimeUtc;
                length = info.Length;
            }
            catch
            {
                modified = DateTime.MinValue;
                lastWriteUtc = DateTime.MinValue;
                length = -1;
            }

            if (length >= 0 &&
                SummaryCache.TryGetValue(file, out var cached) &&
                cached.Length == length &&
                cached.LastWriteUtc == lastWriteUtc &&
                string.Equals(cached.Summary.Name, name, StringComparison.Ordinal))
            {
                list.Add(cached.Summary);
                continue;
            }

            ProfileSummary summary;
            try
            {
                var bytes = File.ReadAllBytes(file);
                using var doc = JsonDocument.Parse(bytes, SummaryDocOptions);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("Configuration root must be a JSON object.");

                var servers = CountArrayProperty(root, "servers");
                var clients = CountArrayProperty(root, "clients");
                var routes = TryGetPropertyIgnoreCase(root, "router", out var router) && router.ValueKind == JsonValueKind.Object
                    ? CountArrayProperty(router, "routes")
                    : 0;
                var apiListeners = TryGetPropertyIgnoreCase(root, "api", out var api) && api.ValueKind == JsonValueKind.Object
                    ? CountArrayProperty(api, "listeners")
                    : 0;

                summary = new ProfileSummary
                {
                    Name = name,
                    FilePath = file,
                    Modified = modified,
                    Servers = servers,
                    Clients = clients,
                    Routes = routes,
                    ApiListeners = apiListeners,
                };
            }
            catch (Exception ex)
            {
                summary = new ProfileSummary
                {
                    Name = name,
                    FilePath = file,
                    Modified = modified,
                    Error = ex.Message,
                };
            }

            if (length >= 0)
                SummaryCache[file] = new CachedSummary(length, lastWriteUtc, summary);
            list.Add(summary);
        }

        if (SummaryCache.Count > seen.Count)
        {
            foreach (var key in SummaryCache.Keys)
            {
                if (!seen.Contains(key))
                    SummaryCache.TryRemove(key, out _);
            }
        }

        list.Sort(static (a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
        return list;
    }

    private static int CountArrayProperty(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind == JsonValueKind.Array
            ? prop.GetArrayLength()
            : 0;

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    public static ConfigFile Load(string name) => ConfigJson.Load(PathFor(name));

    public static void Save(string name, ConfigFile config)
    {
        var path = PathFor(name);
        ConfigJson.Save(path, config);
        // Profiles contain PSKs; do not keep a second plaintext copy in .bak.
        AtomicFile.DeleteBackup(path);
        SummaryCache.TryRemove(path, out _);
    }

    public static string Create(string name, ProfileTemplate template)
    {
        AppPaths.EnsureCreated();
        var unique = UniqueName(name);
        var path = PathFor(unique);
        ConfigJson.Save(path, BuildTemplate(template));
        SummaryCache.TryRemove(path, out _);
        return unique;
    }

    public static string UniqueName(string baseName)
    {
        var name = AppPaths.SanitizeFileName(baseName);
        if (!File.Exists(PathFor(name)))
            return name;
        for (var i = 2; i < 10000; i++)
        {
            var candidate = $"{name} ({i})";
            if (!File.Exists(PathFor(candidate)))
                return candidate;
        }
        return $"{name} {Guid.NewGuid().ToString("N").AsSpan().Slice(0, 4)}";
    }

    public static string Copy(string sourceName, string newName)
    {
        var target = UniqueName(newName);
        var targetPath = PathFor(target);
        File.Copy(PathFor(sourceName), targetPath, false);
        AppPaths.RestrictFile(targetPath);
        AtomicFile.DeleteBackup(targetPath);
        SummaryCache.TryRemove(targetPath, out _);
        return target;
    }

    public static string Rename(string oldName, string newName)
    {
        var oldClean = AppPaths.SanitizeFileName(oldName);
        var newClean = AppPaths.SanitizeFileName(newName);
        if (string.Equals(oldClean, newClean, StringComparison.Ordinal))
            return oldClean;

        var oldPath = PathFor(oldClean);
        if (string.Equals(oldClean, newClean, StringComparison.OrdinalIgnoreCase))
        {
            var targetPathSameCase = PathFor(newClean);
            var tempPath = oldPath + "." + Guid.NewGuid().ToString("N") + ".ren.tmp";
            File.Move(oldPath, tempPath);
            try
            {
                File.Move(tempPath, targetPathSameCase);
            }
            catch
            {
                try { if (File.Exists(tempPath) && !File.Exists(oldPath)) File.Move(tempPath, oldPath); } catch { }
                throw;
            }
            AtomicFile.DeleteBackup(oldPath);
            AtomicFile.DeleteBackup(targetPathSameCase);
            SummaryCache.TryRemove(oldPath, out _);
            SummaryCache.TryRemove(targetPathSameCase, out _);
            return newClean;
        }

        var target = UniqueName(newClean);
        var targetPath = PathFor(target);
        File.Move(oldPath, targetPath);
        AtomicFile.DeleteBackup(oldPath);
        AtomicFile.DeleteBackup(targetPath);
        SummaryCache.TryRemove(oldPath, out _);
        SummaryCache.TryRemove(targetPath, out _);
        return target;
    }

    public static bool Delete(string name)
    {
        var path = PathFor(name);
        SummaryCache.TryRemove(path, out _);
        return AtomicFile.Delete(path);
    }

    public static string Import(string sourcePath)
    {
        _ = ConfigJson.Load(sourcePath); // validate before accepting
        var name = UniqueName(Path.GetFileNameWithoutExtension(sourcePath));
        var targetPath = PathFor(name);
        File.Copy(sourcePath, targetPath, false);
        AppPaths.RestrictFile(targetPath);
        AtomicFile.DeleteBackup(targetPath);
        SummaryCache.TryRemove(targetPath, out _);
        return name;
    }

    public static void Export(string name, string destination)
    {
        File.Copy(PathFor(name), destination, true);
        // Exported JSON contains PSKs; do not leave it world-readable on Unix.
        AppPaths.RestrictFile(destination);
    }

    // -----------------------------------------------------------------------
    // Templates
    // -----------------------------------------------------------------------

    private static ConfigFile BuildTemplate(ProfileTemplate template)
    {
        using var _ = CfgObject.SuppressAnyChanged();
        var cfg = new ConfigFile();
        cfg.Router.DefaultTcpClientName = "direct";
        cfg.Router.DefaultUdpClientName = "direct";
        cfg.Api.Enabled = true;
        cfg.Api.Listeners.Add(new ApiListenerConfig { Network = "tcp", Address = "127.0.0.1:8081" });

        switch (template)
        {
            case ProfileTemplate.Socks5Proxy:
                AddSocksServer(cfg);
                AddDirectClient(cfg);
                break;

            case ProfileTemplate.ShadowsocksClient:
            {
                AddSocksServer(cfg);
                var client = new ClientConfig
                {
                    Name = "ss-2022",
                    Protocol = PskUtil.Aes128,
                    Endpoint = "127.0.0.1:20220",
                    EnableTcp = true,
                    DialerTfo = true,
                    EnableUdp = true,
                    Mtu = 1492,
                };
                cfg.Clients.Add(client);
                AddDirectClient(cfg);
                cfg.Router.DefaultTcpClientName = "ss-2022";
                cfg.Router.DefaultUdpClientName = "ss-2022";
                cfg.Dns.Add(new ResolverConfig { Name = "system", Type = "system" });
                break;
            }

            case ProfileTemplate.ShadowsocksServer:
            {
                var server = new ServerConfig
                {
                    Name = "ss-2022",
                    Protocol = PskUtil.Aes128,
                    Mtu = 1492,
                    Psk = PskUtil.Generate(PskUtil.Aes128),
                };
                server.TcpListeners.Add(new TcpListenerConfig { Network = "tcp", Address = ":20220", FastOpen = true });
                server.UdpListeners.Add(new UdpListenerConfig { Network = "udp", Address = ":20220" });
                cfg.Servers.Add(server);
                AddDirectClient(cfg);
                break;
            }
        }

        return cfg;
    }

    private static void AddSocksServer(ConfigFile cfg)
    {
        var socksServer = new ServerConfig
        {
            Name = "socks5",
            Protocol = "socks5",
            Mtu = 1492,
        };
        socksServer.TcpListeners.Add(new TcpListenerConfig { Network = "tcp", Address = "127.0.0.1:1080", FastOpen = true });
        socksServer.UdpListeners.Add(new UdpListenerConfig { Network = "udp", Address = "127.0.0.1:1080" });
        cfg.Servers.Add(socksServer);
    }

    private static void AddDirectClient(ConfigFile cfg)
    {
        cfg.Clients.Add(new ClientConfig
        {
            Name = "direct",
            Protocol = "direct",
            EnableTcp = true,
            DialerTfo = true,
            EnableUdp = true,
            Mtu = 1492,
        });
    }
}
