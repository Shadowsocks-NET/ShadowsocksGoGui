using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Models;

namespace ShadowsocksGoGui.Services;

public sealed class RuleSetInfo
{
    public string Name { get; set; } = "";
    /// <summary>"domain" or "prefix".</summary>
    public string Kind { get; set; } = "domain";
    public string Path { get; set; } = "";
    /// <summary>Source layout: "gob", "ssgo", "v2ray", "cidr" or "auto".</summary>
    public string Format { get; set; } = "auto";
    public string SourceUrl { get; set; } = "";
    public DateTime? LastUpdated { get; set; }
    public int Count { get; set; }
    public long SizeBytes { get; set; }
    public string LastError { get; set; } = "";

    [JsonIgnore]
    public bool IsGob => string.Equals(Format, "gob", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string DomainSetType => IsGob ? "gob" : "text";

    [JsonIgnore]
    public string FileName => Path.Length > 0 ? System.IO.Path.GetFileName(Path) : Name + (IsGob ? "" : ".txt");
}

public sealed class RulePreset
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Kind { get; init; } = "domain";
    public string Format { get; init; } = "gob";
    /// <summary>"ssgo-gob", "prefix", or "v2ray-text".</summary>
    public string Group { get; init; } = "ssgo-gob";
    public bool Recommended { get; init; }
    public string Url { get; init; } = "";
    public string TitleZh { get; init; } = "";
    public string TitleEn { get; init; } = "";
    public string DescZh { get; init; } = "";
    public string DescEn { get; init; } = "";
}

public sealed class GeoIpInfo
{
    public string Path { get; set; } = "";
    public string Variant { get; set; } = "country";
    public string SourceUrl { get; set; } = "";
    public DateTime? LastUpdated { get; set; }
    public long SizeBytes { get; set; }
    public string LastError { get; set; } = "";

    [JsonIgnore]
    public bool Exists => !string.IsNullOrWhiteSpace(Path) && File.Exists(Path);
}

public sealed class GeoIpPreset
{
    public string Id { get; init; } = "";
    public string Url { get; init; } = "";
    public string TitleZh { get; init; } = "";
    public string TitleEn { get; init; } = "";
    public string DescZh { get; init; } = "";
    public string DescEn { get; init; } = "";
}

public sealed record RoutingApplyResult(
    int DomainSetsApplied,
    int PrefixSetsApplied,
    int RoutesAdded,
    bool GeoIpSet,
    bool DirectClientAdded,
    bool SystemResolverAdded);

/// <summary>Global library of domain sets (gob &amp; text), prefix sets, and GeoIP MMDB, shared by every profile.</summary>
public static partial class RuleSetService
{
    /// <summary>Upper bound for a downloaded rule set or GeoIP database.</summary>
    private const long MaxRuleSetBytes = 64L * 1024 * 1024;

    private static readonly byte[] GobMarker = "BuilderGob"u8.ToArray();
    private static readonly byte[] MaxMindMarker = [0xAB, 0xCD, 0xEF, (byte)'M', (byte)'a', (byte)'x', (byte)'M', (byte)'i', (byte)'n', (byte)'d', (byte)'.', (byte)'c', (byte)'o', (byte)'m'];

    [GeneratedRegex(@"[^A-Za-z0-9._\-!@]+", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidRuleNameCharsRegex();

    private static readonly Lock Gate = new();
    private static List<RuleSetInfo> _sets = [];
    private static GeoIpInfo _geoIp = new();
    private static string? _loadedRoot;
    private static string _loadError = "";
    public static event EventHandler? Changed;

    public static string LoadError
    {
        get { lock (Gate) return _loadError; }
    }

    public static bool IsReadOnly
    {
        get { lock (Gate) return _loadError.Length > 0; }
    }

    public static IReadOnlyList<RulePreset> Catalog { get; } = BuildCatalog();

    public static IReadOnlyList<GeoIpPreset> GeoIpPresets { get; } = BuildGeoIpPresets();

    private static IReadOnlyList<GeoIpPreset> BuildGeoIpPresets()
    {
        const string geoBase = "https://raw.githubusercontent.com/Loyalsoldier/geoip/release/";
        return
        [
            new GeoIpPreset
            {
                Id = "country",
                Url = geoBase + "Country.mmdb",
                TitleZh = "Country.mmdb（Loyalsoldier 增强版，推荐）",
                TitleEn = "Country.mmdb (Loyalsoldier enhanced, recommended)",
                DescZh = "覆盖全球国家码并强化 CN 准确性，适合 toGeoIPCountries 与期望国家校验。",
                DescEn = "Full country database with enhanced CN accuracy for GeoIP routing and expected-country checks.",
            },
            new GeoIpPreset
            {
                Id = "cn-private",
                Url = geoBase + "Country-only-cn-private.mmdb",
                TitleZh = "Country-only-cn-private.mmdb（精简 CN + 私有）",
                TitleEn = "Country-only-cn-private.mmdb (compact CN + private)",
                DescZh = "仅保留 CN 与私有网段（约 300 KB），内存占用极低，适合只需要识别国内 IP 的分流。",
                DescEn = "Contains only CN and private ranges (~300 KB) for minimal memory use when only CN matching is needed.",
            },
            new GeoIpPreset
            {
                Id = "geolite2",
                Url = geoBase + "GeoLite2-Country.mmdb",
                TitleZh = "GeoLite2-Country.mmdb（原版 MaxMind）",
                TitleEn = "GeoLite2-Country.mmdb (upstream MaxMind)",
                DescZh = "上游 MaxMind GeoLite2-Country 数据库。",
                DescEn = "Upstream MaxMind GeoLite2-Country database.",
            },
        ];
    }

    private static IReadOnlyList<RulePreset> BuildCatalog()
    {
        const string ssgo = "https://raw.githubusercontent.com/database64128/shadowsocks-go-domain-sets/release/";
        const string ip = "https://raw.githubusercontent.com/Loyalsoldier/geoip/release/text/";
        const string v2 = "https://raw.githubusercontent.com/Loyalsoldier/v2ray-rules-dat/release/";
        return
        [
            // Official shadowsocks-go gob binary domain sets (fast load, low memory)
            new RulePreset
            {
                Id = "ssgo-category-ads-all", Name = "category-ads-all", Kind = "domain", Format = "gob", Group = "ssgo-gob", Recommended = true,
                Url = ssgo + "ss-go-gob-category-ads-all",
                TitleZh = "广告与追踪拦截（category-ads-all）", TitleEn = "Ads & trackers (category-ads-all)",
                DescZh = "shadowsocks-go 官方 gob 二进制域名集，推荐首条路由指向 reject。",
                DescEn = "Official shadowsocks-go gob binary set; typically routed first to reject.",
            },
            new RulePreset
            {
                Id = "ssgo-private", Name = "private", Kind = "domain", Format = "gob", Group = "ssgo-gob", Recommended = true,
                Url = ssgo + "ss-go-gob-private",
                TitleZh = "局域网与私有域名（private）", TitleEn = "Private / LAN domains (private)",
                DescZh = "路由器管理域名、.local / .lan 与保留后缀，推荐直连。",
                DescEn = "Router admin, .local / .lan, and reserved private domains; typically routed direct.",
            },
            new RulePreset
            {
                Id = "ssgo-cn", Name = "cn", Kind = "domain", Format = "gob", Group = "ssgo-gob", Recommended = true,
                Url = ssgo + "ss-go-gob-cn",
                TitleZh = "中国大陆域名（cn）", TitleEn = "China domains (cn)",
                DescZh = "官方编译的中国大陆域名集（gob 后缀树），推荐直连。",
                DescEn = "Official compiled China domain set (gob suffix trie); typically routed direct.",
            },
            new RulePreset
            {
                Id = "ssgo-geolocation-!cn@cn", Name = "geolocation-!cn@cn", Kind = "domain", Format = "gob", Group = "ssgo-gob", Recommended = true,
                Url = ssgo + "ss-go-gob-geolocation-!cn@cn",
                TitleZh = "境外服务国内解析（geolocation-!cn@cn）", TitleEn = "Non-CN services with CN CDN (geolocation-!cn@cn)",
                DescZh = "如 Apple/Microsoft CDN 等境外服务在国内有节点的域名，配合期望 GeoIP=CN 校验直连。",
                DescEn = "Global services with China CDN endpoints; pair with expected GeoIP=CN verification for direct routing.",
            },
            new RulePreset
            {
                Id = "ssgo-connectivity-check", Name = "connectivity-check", Kind = "domain", Format = "gob", Group = "ssgo-gob",
                Url = ssgo + "ss-go-gob-connectivity-check",
                TitleZh = "连通性检测域名（connectivity-check）", TitleEn = "Connectivity check domains",
                DescZh = "Android / Windows / Apple / Firefox 网络连通性探测域名。",
                DescEn = "OS and browser captive-portal / connectivity check domains.",
            },
            new RulePreset
            {
                Id = "ssgo-google", Name = "google", Kind = "domain", Format = "gob", Group = "ssgo-gob",
                Url = ssgo + "ss-go-gob-google",
                TitleZh = "Google 域名（google）", TitleEn = "Google domains (google)",
                DescZh = "Google / YouTube 等相关域名集合（gob）。",
                DescEn = "Google and related service domains (gob).",
            },
            new RulePreset
            {
                Id = "ssgo-bing", Name = "bing", Kind = "domain", Format = "gob", Group = "ssgo-gob",
                Url = ssgo + "ss-go-gob-bing",
                TitleZh = "Bing 域名（bing）", TitleEn = "Bing domains (bing)",
                DescZh = "Microsoft Bing 相关域名集合（gob）。",
                DescEn = "Microsoft Bing domains (gob).",
            },
            new RulePreset
            {
                Id = "ssgo-telegram", Name = "telegram", Kind = "domain", Format = "gob", Group = "ssgo-gob",
                Url = ssgo + "ss-go-gob-telegram",
                TitleZh = "Telegram 域名（telegram）", TitleEn = "Telegram domains (telegram)",
                DescZh = "Telegram 相关域名集合（gob）。",
                DescEn = "Telegram service domains (gob).",
            },
            new RulePreset
            {
                Id = "ssgo-netflix", Name = "netflix", Kind = "domain", Format = "gob", Group = "ssgo-gob",
                Url = ssgo + "ss-go-gob-netflix",
                TitleZh = "Netflix 域名（netflix）", TitleEn = "Netflix domains (netflix)",
                DescZh = "Netflix 流媒体域名集合（gob），可用于分流到特定节点。",
                DescEn = "Netflix streaming domains (gob), useful for routing to specific nodes.",
            },
            new RulePreset
            {
                Id = "ssgo-spotify", Name = "spotify", Kind = "domain", Format = "gob", Group = "ssgo-gob",
                Url = ssgo + "ss-go-gob-spotify",
                TitleZh = "Spotify 域名（spotify）", TitleEn = "Spotify domains (spotify)",
                DescZh = "Spotify 音乐流媒体域名集合（gob）。",
                DescEn = "Spotify streaming domains (gob).",
            },
            new RulePreset
            {
                Id = "ssgo-ookla-speedtest", Name = "ookla-speedtest", Kind = "domain", Format = "gob", Group = "ssgo-gob",
                Url = ssgo + "ss-go-gob-ookla-speedtest",
                TitleZh = "Speedtest 测速域名（ookla-speedtest）", TitleEn = "Ookla Speedtest domains",
                DescZh = "Speedtest.net 测速相关域名集合（gob）。",
                DescEn = "Ookla Speedtest domains (gob).",
            },
            new RulePreset
            {
                Id = "ssgo-digitalocean", Name = "digitalocean", Kind = "domain", Format = "gob", Group = "ssgo-gob",
                Url = ssgo + "ss-go-gob-digitalocean",
                TitleZh = "DigitalOcean 域名（digitalocean）", TitleEn = "DigitalOcean domains",
                DescZh = "DigitalOcean 相关域名集合（gob）。",
                DescEn = "DigitalOcean service domains (gob).",
            },
            new RulePreset
            {
                Id = "ssgo-vultr", Name = "vultr", Kind = "domain", Format = "gob", Group = "ssgo-gob",
                Url = ssgo + "ss-go-gob-vultr",
                TitleZh = "Vultr 域名（vultr）", TitleEn = "Vultr domains",
                DescZh = "Vultr 相关域名集合（gob）。",
                DescEn = "Vultr service domains (gob).",
            },

            // IP prefix sets (CIDR text)
            new RulePreset
            {
                Id = "private", Name = "private", Kind = "prefix", Format = "cidr", Group = "prefix", Recommended = true,
                Url = ip + "private.txt",
                TitleZh = "私有 / 内网 IP（private）", TitleEn = "Private / LAN IP (private)",
                DescZh = "RFC 1918 / 回环 / 链路本地等内网网段，推荐直连。",
                DescEn = "RFC 1918, loopback, and link-local ranges; typically routed direct.",
            },
            new RulePreset
            {
                Id = "cn-ip", Name = "cn-ip", Kind = "prefix", Format = "cidr", Group = "prefix",
                Url = ip + "cn.txt",
                TitleZh = "中国大陆 IP（cn-ip）", TitleEn = "China IP ranges (cn-ip)",
                DescZh = "中国大陆 IPv4/IPv6 网段，适合不用 GeoIP 数据库时直连。",
                DescEn = "Mainland China IPv4/IPv6 CIDR list, useful when not using GeoIP MMDB.",
            },
            new RulePreset
            {
                Id = "cloudflare-ip", Name = "cloudflare-ip", Kind = "prefix", Format = "cidr", Group = "prefix",
                Url = ip + "cloudflare.txt",
                TitleZh = "Cloudflare IP", TitleEn = "Cloudflare IP",
                DescZh = "Cloudflare 的 IPv4/IPv6 网段。",
                DescEn = "Cloudflare IPv4/IPv6 ranges.",
            },
            new RulePreset
            {
                Id = "google-ip", Name = "google-ip", Kind = "prefix", Format = "cidr", Group = "prefix",
                Url = ip + "google.txt",
                TitleZh = "Google IP", TitleEn = "Google IP",
                DescZh = "Google 的 IPv4/IPv6 网段。",
                DescEn = "Google IPv4/IPv6 ranges.",
            },
            new RulePreset
            {
                Id = "telegram-ip", Name = "telegram-ip", Kind = "prefix", Format = "cidr", Group = "prefix",
                Url = ip + "telegram.txt",
                TitleZh = "Telegram IP", TitleEn = "Telegram IP",
                DescZh = "Telegram 的 IPv4/IPv6 网段。",
                DescEn = "Telegram IPv4/IPv6 ranges.",
            },
            new RulePreset
            {
                Id = "netflix-ip", Name = "netflix-ip", Kind = "prefix", Format = "cidr", Group = "prefix",
                Url = ip + "netflix.txt",
                TitleZh = "Netflix IP", TitleEn = "Netflix IP",
                DescZh = "Netflix 使用的网段。",
                DescEn = "Ranges used by Netflix.",
            },

            // Classic Loyalsoldier v2ray text domain lists (auto-normalized to shadowsocks-go text)
            new RulePreset
            {
                Id = "v2-ads", Name = "ads-text", Kind = "domain", Format = "v2ray", Group = "v2ray-text",
                Url = v2 + "reject-list.txt",
                TitleZh = "广告与追踪（v2ray 文本）", TitleEn = "Ads & trackers (v2ray text)",
                DescZh = "来自 Loyalsoldier/v2ray-rules-dat 的 reject-list，自动转为 ss-go 文本格式。",
                DescEn = "Loyalsoldier/v2ray-rules-dat reject-list, normalized to ss-go text.",
            },
            new RulePreset
            {
                Id = "v2-proxy", Name = "proxy", Kind = "domain", Format = "v2ray", Group = "v2ray-text",
                Url = v2 + "proxy-list.txt",
                TitleZh = "常见代理域名（proxy-list）", TitleEn = "Proxied domains (proxy-list)",
                DescZh = "常见需要走代理的域名集合（v2ray 文本）。",
                DescEn = "Commonly proxied domains (v2ray text).",
            },
            new RulePreset
            {
                Id = "v2-gfw", Name = "gfw", Kind = "domain", Format = "v2ray", Group = "v2ray-text",
                Url = v2 + "gfw.txt",
                TitleZh = "GFW 域名（gfw.txt）", TitleEn = "GFW domains (gfw.txt)",
                DescZh = "gfw.txt 域名集合（v2ray 文本）。",
                DescEn = "Domain list from gfw.txt (v2ray text).",
            },
            new RulePreset
            {
                Id = "v2-apple-cn", Name = "apple-cn", Kind = "domain", Format = "v2ray", Group = "v2ray-text",
                Url = v2 + "apple-cn.txt",
                TitleZh = "Apple 中国域名（apple-cn）", TitleEn = "Apple China domains (apple-cn)",
                DescZh = "Apple 在中国大陆可直连的域名（v2ray 文本）。",
                DescEn = "Apple domains that work directly in mainland China (v2ray text).",
            },
            new RulePreset
            {
                Id = "v2-google-cn", Name = "google-cn", Kind = "domain", Format = "v2ray", Group = "v2ray-text",
                Url = v2 + "google-cn.txt",
                TitleZh = "Google 中国域名（google-cn）", TitleEn = "Google China domains (google-cn)",
                DescZh = "Google 在中国大陆可直连的域名（v2ray 文本）。",
                DescEn = "Google domains that work directly in mainland China (v2ray text).",
            },
        ];
    }

    private static void EnsureLoaded()
    {
        var root = AppPaths.DataRoot;
        var needsLoad = false;
        lock (Gate)
            needsLoad = !string.Equals(_loadedRoot, root, StringComparison.Ordinal);
        if (needsLoad)
            Reload();
    }

    public static IReadOnlyList<RuleSetInfo> All()
    {
        EnsureLoaded();
        lock (Gate)
            return _sets.ToArray();
    }

    public static IReadOnlyList<RuleSetInfo> ForKind(string kind)
    {
        EnsureLoaded();
        List<RuleSetInfo> result;
        lock (Gate)
        {
            result = new List<RuleSetInfo>(_sets.Count);
            foreach (var s in _sets)
            {
                if (s.Kind == kind)
                    result.Add(s);
            }
        }
        result.Sort(static (a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
        return result;
    }

    public static RuleSetInfo? Find(string kind, string name)
    {
        EnsureLoaded();
        lock (Gate)
        {
            foreach (var s in _sets)
            {
                if (string.Equals(s.Kind, kind, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return s;
                }
            }
            return null;
        }
    }

    public static GeoIpInfo GetGeoIp()
    {
        EnsureLoaded();
        lock (Gate)
        {
            if (string.IsNullOrWhiteSpace(_geoIp.Path))
                _geoIp.Path = AppPaths.GeoIpDbFile;
            if (File.Exists(_geoIp.Path) && _geoIp.SizeBytes <= 0)
            {
                try
                {
                    var fi = new FileInfo(_geoIp.Path);
                    _geoIp.SizeBytes = fi.Length;
                    _geoIp.LastUpdated ??= fi.LastWriteTime;
                }
                catch
                {
                }
            }
            return new GeoIpInfo
            {
                Path = _geoIp.Path,
                Variant = string.IsNullOrWhiteSpace(_geoIp.Variant) ? "country" : _geoIp.Variant,
                SourceUrl = _geoIp.SourceUrl,
                LastUpdated = _geoIp.LastUpdated,
                SizeBytes = File.Exists(_geoIp.Path) ? _geoIp.SizeBytes : 0,
                LastError = _geoIp.LastError,
            };
        }
    }

    public static void Reload()
    {
        AppPaths.EnsureCreated();
        LibraryFile? loaded = null;
        var error = "";
        var fileExisted = File.Exists(AppPaths.RuleLibraryFile);

        if (fileExisted)
        {
            loaded = TryReadLibrary(AppPaths.RuleLibraryFile, out error);
            if (loaded is null)
            {
                var backup = AppPaths.RuleLibraryFile + ".bak";
                if (File.Exists(backup))
                    loaded = TryReadLibrary(backup, out _);
            }
        }
        else
        {
            loaded = new LibraryFile();
        }

        lock (Gate)
        {
            _sets = loaded?.Sets ?? new List<RuleSetInfo>();
            _geoIp = loaded?.GeoIp ?? new GeoIpInfo { Path = AppPaths.GeoIpDbFile, Variant = "country" };
            if (string.IsNullOrWhiteSpace(_geoIp.Path))
                _geoIp.Path = AppPaths.GeoIpDbFile;
            _loadError = loaded is null ? error : "";
            _loadedRoot = AppPaths.DataRoot;
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static LibraryFile? TryReadLibrary(string path, out string error)
    {
        error = "";
        try
        {
            var bytes = File.ReadAllBytes(path);
            return JsonSerializer.Deserialize(bytes, AppJsonContext.Indented.LibraryFile) ?? new LibraryFile();
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Diag.Exception($"RuleSetService.TryReadLibrary({Path.GetFileName(path)})", ex);
            return null;
        }
    }

    internal sealed class LibraryFile
    {
        public List<RuleSetInfo> Sets { get; set; } = [];
        public GeoIpInfo? GeoIp { get; set; }
    }

    public static void Save()
    {
        EnsureLoaded();
        byte[] jsonBytes;
        lock (Gate)
        {
            if (_loadError.Length > 0)
                return;
            jsonBytes = JsonSerializer.SerializeToUtf8Bytes(new LibraryFile { Sets = _sets, GeoIp = _geoIp }, AppJsonContext.Indented.LibraryFile);
        }
        AppPaths.EnsureCreated();
        AtomicFile.WriteAllBytes(AppPaths.RuleLibraryFile, jsonBytes);
        AppPaths.RestrictFile(AppPaths.RuleLibraryFile);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static RuleSetInfo CreateEmpty(string kind, string name, string format = "auto")
    {
        EnsureLoaded();
        var unique = UniqueName(kind, name);
        var info = new RuleSetInfo
        {
            Name = unique,
            Kind = kind,
            Format = format,
            Path = PathFor(kind, unique, format),
            Count = 0,
        };
        Directory.CreateDirectory(kind == "domain" ? AppPaths.DomainRulesDir : AppPaths.PrefixRulesDir);
        if (!info.IsGob)
        {
            AtomicFile.WriteAllText(info.Path, $"# {unique}\n# empty rule set\n");
            AppPaths.RestrictFile(info.Path);
        }
        lock (Gate)
            _sets.Add(info);
        Save();
        return info;
    }

    public static string UniqueName(string kind, string baseName)
    {
        EnsureLoaded();
        var name = CleanRuleName(baseName, kind);
        if (Find(kind, name) is null)
            return name;
        for (var i = 2; i < 1000; i++)
        {
            var candidate = $"{name}-{i}";
            if (Find(kind, candidate) is null)
                return candidate;
        }
        return $"{name}-{Guid.NewGuid().ToString("N").AsSpan().Slice(0, 4)}";
    }

    public static string InferNameFromFileName(string fileName, string fallback = "rules")
    {
        var raw = Path.GetFileName(fileName ?? "").Trim();
        if (raw.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
            raw.EndsWith(".gob", StringComparison.OrdinalIgnoreCase))
        {
            raw = raw.Substring(0, raw.Length - 4);
        }
        if (raw.StartsWith("ss-go-gob-", StringComparison.OrdinalIgnoreCase))
            raw = raw.Substring("ss-go-gob-".Length);
        else if (raw.StartsWith("ss-go-", StringComparison.OrdinalIgnoreCase))
            raw = raw.Substring("ss-go-".Length);
        return CleanRuleName(raw, fallback);
    }

    private static string CleanRuleName(string raw, string fallback)
    {
        var name = InvalidRuleNameCharsRegex().Replace((raw ?? "").Trim(), "-").Trim('-', '.');
        return AppPaths.SanitizeFileName(name.Length == 0 ? fallback : name);
    }

    public static string PathFor(string kind, string name, string format = "auto")
    {
        var dir = kind == "domain" ? AppPaths.DomainRulesDir : AppPaths.PrefixRulesDir;
        var clean = AppPaths.SanitizeFileName(name);
        if (kind == "domain" && string.Equals(format, "gob", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(dir, "ss-go-gob-" + clean);
        return Path.Combine(dir, clean + ".txt");
    }

    public static async Task<(bool Ok, string Message)> DownloadAsync(
        RuleSetInfo info, IProgress<string>? progress = null, CancellationToken ct = default, bool deferSave = false)
    {
        EnsureLoaded();
        string sourceUrl, kind, name, format, currentPath;
        bool isGobConfigured;
        lock (Gate)
        {
            sourceUrl = info.SourceUrl;
            kind = info.Kind;
            name = info.Name;
            format = info.Format;
            currentPath = info.Path;
            isGobConfigured = info.IsGob;
        }
        if (string.IsNullOrWhiteSpace(sourceUrl))
            return (false, "No source URL.");
        if (!SafeHttp.TryParseHttps(sourceUrl, out _, out _))
        {
            var err = Loc.T("rules.httpsOnly");
            lock (Gate) info.LastError = err;
            if (!deferSave) Save();
            return (false, err);
        }
        try
        {
            var bytes = await DownloadBytesWithMirrorsAsync(sourceUrl, progress, ct);

            if (LooksLikeHtml(bytes))
            {
                const string err = "The URL returned an HTML page, not a rule list.";
                lock (Gate) info.LastError = err;
                if (!deferSave) Save();
                return (false, err);
            }

            var isGob = kind == "domain" &&
                        (isGobConfigured || (string.Equals(format, "auto", StringComparison.OrdinalIgnoreCase) && LooksLikeGob(bytes)));

            if (isGob)
            {
                if (!LooksLikeGob(bytes))
                {
                    var err = Loc.T("rules.invalidGob");
                    lock (Gate) info.LastError = err;
                    if (!deferSave) Save();
                    return (false, err);
                }

                var targetPath = PathFor(kind, name, "gob");
                Directory.CreateDirectory(AppPaths.DomainRulesDir);
                AtomicFile.WriteAllBytes(targetPath, bytes);
                AppPaths.RestrictFile(targetPath);
                if (!string.IsNullOrWhiteSpace(currentPath) &&
                    !string.Equals(currentPath, targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    AtomicFile.Delete(currentPath);
                }

                lock (Gate)
                {
                    info.Format = "gob";
                    info.Path = targetPath;
                    info.Count = 0;
                    info.SizeBytes = bytes.Length;
                    info.LastUpdated = DateTime.Now;
                    info.LastError = "";
                    UpsertLocked(info);
                }
                if (!deferSave) Save();
                return (true, $"gob · {AtomicFile.FormatByteLimit(bytes.Length)}");
            }

            var text = Encoding.UTF8.GetString(bytes);
            var normalized = kind == "domain"
                ? NormalizeDomain(text, format, name, PrivacyText.SourceLabel(sourceUrl))
                : NormalizePrefix(text, name, PrivacyText.SourceLabel(sourceUrl));

            var textTargetPath = PathFor(kind, name, format);
            Directory.CreateDirectory(kind == "domain" ? AppPaths.DomainRulesDir : AppPaths.PrefixRulesDir);
            AtomicFile.WriteAllText(textTargetPath, normalized.Text);
            AppPaths.RestrictFile(textTargetPath);
            if (!string.IsNullOrWhiteSpace(currentPath) &&
                !string.Equals(currentPath, textTargetPath, StringComparison.OrdinalIgnoreCase))
            {
                AtomicFile.Delete(currentPath);
            }

            var sizeBytes = Encoding.UTF8.GetByteCount(normalized.Text);
            lock (Gate)
            {
                info.Path = textTargetPath;
                info.Count = normalized.Count;
                info.SizeBytes = sizeBytes;
                info.LastUpdated = DateTime.Now;
                info.LastError = "";
                UpsertLocked(info);
            }
            if (!deferSave) Save();
            return (true, Loc.F("rules.entriesCount", normalized.Count));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var scrubbed = PrivacyText.Scrub(sourceUrl, ex.Message);
            lock (Gate) info.LastError = scrubbed;
            if (!deferSave) Save();
            return (false, scrubbed);
        }
    }

    public static async Task<(bool Ok, string Message)> ImportAsync(
        string kind, string name, string sourceFile, string format, CancellationToken ct = default)
    {
        EnsureLoaded();
        try
        {
            var fi = new FileInfo(sourceFile);
            if (fi.Length > MaxRuleSetBytes)
                return (false, "Rule set is larger than 64 MB.");

            var bytes = await File.ReadAllBytesAsync(sourceFile, ct);
            var isGob = kind == "domain" &&
                        (string.Equals(format, "gob", StringComparison.OrdinalIgnoreCase) ||
                         (string.Equals(format, "auto", StringComparison.OrdinalIgnoreCase) && LooksLikeGob(bytes)));

            var cleanedName = InferNameFromFileName(name, kind);
            var unique = UniqueName(kind, cleanedName);

            if (isGob)
            {
                if (!LooksLikeGob(bytes))
                    return (false, Loc.T("rules.invalidGob"));

                var info = new RuleSetInfo
                {
                    Name = unique,
                    Kind = kind,
                    Format = "gob",
                    Path = PathFor(kind, unique, "gob"),
                    SizeBytes = bytes.Length,
                    LastUpdated = DateTime.Now,
                };
                Directory.CreateDirectory(AppPaths.DomainRulesDir);
                AtomicFile.WriteAllBytes(info.Path, bytes);
                AppPaths.RestrictFile(info.Path);
                lock (Gate)
                    UpsertLocked(info);
                Save();
                return (true, $"{unique} (gob · {AtomicFile.FormatByteLimit(bytes.Length)})");
            }

            var text = Encoding.UTF8.GetString(bytes);
            var targetInfo = new RuleSetInfo
            {
                Name = unique,
                Kind = kind,
                Format = format,
                Path = PathFor(kind, unique, format),
            };
            var normalized = kind == "domain"
                ? NormalizeDomain(text, format, unique, Path.GetFileName(sourceFile))
                : NormalizePrefix(text, unique, Path.GetFileName(sourceFile));
            Directory.CreateDirectory(kind == "domain" ? AppPaths.DomainRulesDir : AppPaths.PrefixRulesDir);
            AtomicFile.WriteAllText(targetInfo.Path, normalized.Text);
            AppPaths.RestrictFile(targetInfo.Path);
            targetInfo.Count = normalized.Count;
            targetInfo.SizeBytes = Encoding.UTF8.GetByteCount(normalized.Text);
            targetInfo.LastUpdated = DateTime.Now;
            lock (Gate)
                UpsertLocked(targetInfo);
            Save();
            return (true, $"{unique} ({Loc.F("rules.entriesCount", normalized.Count)})");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static async Task<(bool Ok, string Message)> DownloadGeoIpAsync(
        string? variant = null, string? customUrl = null, IProgress<string>? progress = null, CancellationToken ct = default, bool deferSave = false)
    {
        EnsureLoaded();
        var preset = GeoIpPresets.FirstOrDefault(p => string.Equals(p.Id, variant, StringComparison.OrdinalIgnoreCase))
                     ?? GeoIpPresets[0];
        var url = !string.IsNullOrWhiteSpace(customUrl) ? customUrl.Trim() : preset.Url;
        if (!SafeHttp.TryParseHttps(url, out _, out _))
        {
            var err = Loc.T("rules.httpsOnly");
            lock (Gate) _geoIp.LastError = err;
            if (!deferSave) Save();
            return (false, err);
        }

        try
        {
            var bytes = await DownloadBytesWithMirrorsAsync(url, progress, ct);

            if (LooksLikeHtml(bytes) || !IsValidMmdb(bytes))
            {
                var err = Loc.T("rules.invalidMmdb");
                lock (Gate) _geoIp.LastError = err;
                if (!deferSave) Save();
                return (false, err);
            }

            Directory.CreateDirectory(AppPaths.GeoIpDir);
            AtomicFile.WriteAllBytes(AppPaths.GeoIpDbFile, bytes);
            AppPaths.RestrictFile(AppPaths.GeoIpDbFile);
            lock (Gate)
            {
                _geoIp.Path = AppPaths.GeoIpDbFile;
                _geoIp.Variant = !string.IsNullOrWhiteSpace(customUrl) ? "custom" : preset.Id;
                _geoIp.SourceUrl = url;
                _geoIp.SizeBytes = bytes.Length;
                _geoIp.LastUpdated = DateTime.Now;
                _geoIp.LastError = "";
            }
            if (!deferSave) Save();
            return (true, AtomicFile.FormatByteLimit(bytes.Length));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var scrubbed = PrivacyText.Scrub(url, ex.Message);
            lock (Gate) _geoIp.LastError = scrubbed;
            if (!deferSave) Save();
            return (false, scrubbed);
        }
    }

    public static async Task<(bool Ok, string Message)> ImportGeoIpAsync(string sourceFile, CancellationToken ct = default)
    {
        EnsureLoaded();
        try
        {
            var fi = new FileInfo(sourceFile);
            if (fi.Length > MaxRuleSetBytes)
                return (false, "GeoIP database is larger than 64 MB.");
            var bytes = await File.ReadAllBytesAsync(sourceFile, ct);
            if (!IsValidMmdb(bytes))
                return (false, Loc.T("rules.invalidMmdb"));

            Directory.CreateDirectory(AppPaths.GeoIpDir);
            AtomicFile.WriteAllBytes(AppPaths.GeoIpDbFile, bytes);
            AppPaths.RestrictFile(AppPaths.GeoIpDbFile);
            lock (Gate)
            {
                _geoIp.Path = AppPaths.GeoIpDbFile;
                _geoIp.Variant = "custom";
                _geoIp.SizeBytes = bytes.Length;
                _geoIp.LastUpdated = DateTime.Now;
                _geoIp.LastError = "";
            }
            Save();
            return (true, AtomicFile.FormatByteLimit(bytes.Length));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static bool DeleteGeoIp()
    {
        EnsureLoaded();
        var path = GetGeoIp().Path;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            AtomicFile.Delete(path);
        lock (Gate)
        {
            _geoIp.LastUpdated = null;
            _geoIp.SizeBytes = 0;
            _geoIp.LastError = "";
        }
        Save();
        return true;
    }

    public static bool Delete(RuleSetInfo info)
    {
        EnsureLoaded();
        lock (Gate)
        {
            _sets.RemoveAll(s =>
                string.Equals(s.Kind, info.Kind, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(s.Name, info.Name, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(info.Path))
            AtomicFile.Delete(info.Path);
        Save();
        AtomicFile.DeleteBackup(AppPaths.RuleLibraryFile);
        return true;
    }

    public static string Preview(RuleSetInfo info, int maxLines = 60)
    {
        try
        {
            if (!File.Exists(info.Path))
                return "(file not found)";
            if (info.IsGob)
            {
                var fi = new FileInfo(info.Path);
                var sbGob = new StringBuilder();
                sbGob.AppendLine($"Name: {info.Name}");
                sbGob.AppendLine("Format: shadowsocks-go gob (binary suffix trie)");
                sbGob.AppendLine($"Path: {info.Path}");
                sbGob.AppendLine($"Size: {AtomicFile.FormatByteLimit(fi.Length)} ({fi.Length:N0} bytes)");
                if (info.LastUpdated is { } updated)
                    sbGob.AppendLine($"Updated: {updated:yyyy-MM-dd HH:mm:ss}");
                if (info.SourceUrl.Length > 0)
                    sbGob.AppendLine($"Source: {PrivacyText.SourceLabel(info.SourceUrl)}");
                sbGob.AppendLine();
                sbGob.AppendLine(Loc.T("rules.gobPreviewNote"));
                return sbGob.ToString();
            }

            var sb = new StringBuilder();
            var ruleLines = 0;
            var totalLines = 0;
            var maxTotalLines = Math.Max(maxLines * 3, 120);
            foreach (var line in File.ReadLines(info.Path))
            {
                if (ruleLines >= maxLines || totalLines >= maxTotalLines)
                {
                    sb.AppendLine("…");
                    break;
                }
                if (line.Trim().Length == 0)
                    continue;
                totalLines++;
                if (line.StartsWith('#'))
                {
                    sb.AppendLine(line);
                    continue;
                }
                sb.AppendLine(line);
                ruleLines++;
            }
            return sb.ToString();
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Applies the standard shadowsocks-go routing framework (ads -> reject, private/cn/CN-GeoIP -> direct,
    /// geolocation-!cn@cn with expected CN GeoIP -> direct) to <paramref name="cfg"/> using rules present
    /// in the global library. Existing custom routes, servers, clients, and secrets are preserved.
    /// </summary>
    public static RoutingApplyResult ApplyRecommendedRouting(ConfigFile cfg)
    {
        EnsureLoaded();

        var domainSetsApplied = 0;
        var prefixSetsApplied = 0;
        var routesAdded = 0;
        var geoIpSet = false;
        var directClientAdded = false;
        var systemResolverAdded = false;

        using (CfgObject.SuppressAnyChanged())
        {
            var geo = GetGeoIp();
            if (geo.Exists)
            {
                cfg.Router.GeoLite2CountryDbPath = geo.Path;
                geoIpSet = true;
            }
            var hasGeoIp = !string.IsNullOrWhiteSpace(cfg.Router.GeoLite2CountryDbPath);

            var existingDomains = new Dictionary<string, DomainSetConfig>(cfg.Router.DomainSets.Count, StringComparer.Ordinal);
            foreach (var ds in cfg.Router.DomainSets)
                existingDomains.TryAdd(ds.Name, ds);

            ReadOnlySpan<string> recommendedDomains = ["category-ads-all", "private", "cn", "geolocation-!cn@cn"];
            var declaredDomains = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in recommendedDomains)
            {
                var info = Find("domain", name);
                if (info is null || !File.Exists(info.Path))
                    continue;
                if (!existingDomains.TryGetValue(name, out var existing))
                {
                    var created = new DomainSetConfig
                    {
                        Name = info.Name,
                        Type = info.DomainSetType,
                        Path = info.Path,
                    };
                    cfg.Router.DomainSets.Add(created);
                    existingDomains[info.Name] = created;
                    domainSetsApplied++;
                }
                else if (existing.Path != info.Path || existing.Type != info.DomainSetType)
                {
                    existing.Path = info.Path;
                    existing.Type = info.DomainSetType;
                    domainSetsApplied++;
                }
                declaredDomains.Add(info.Name);
            }

            var declaredPrivatePrefix = false;
            var privatePrefix = Find("prefix", "private");
            if (privatePrefix is not null && File.Exists(privatePrefix.Path))
            {
                PrefixSetConfig? existing = null;
                foreach (var ps in cfg.Router.PrefixSets)
                {
                    if (ps.Name == privatePrefix.Name)
                    {
                        existing = ps;
                        break;
                    }
                }
                if (existing is null)
                {
                    cfg.Router.PrefixSets.Add(new PrefixSetConfig
                    {
                        Name = privatePrefix.Name,
                        Path = privatePrefix.Path,
                    });
                    prefixSetsApplied++;
                }
                else if (existing.Path != privatePrefix.Path)
                {
                    existing.Path = privatePrefix.Path;
                    prefixSetsApplied++;
                }
                declaredPrivatePrefix = true;
            }

            // Ensure a direct client exists so direct routes validate cleanly.
            ClientConfig? directClient = null;
            ClientConfig? namedDirectClient = null;
            foreach (var c in cfg.Clients)
            {
                if (string.Equals(c.Protocol, "direct", StringComparison.OrdinalIgnoreCase))
                {
                    directClient = c;
                    break;
                }
                if (namedDirectClient is null && string.Equals(c.Name, "direct", StringComparison.Ordinal))
                    namedDirectClient = c;
            }
            directClient ??= namedDirectClient;
            if (directClient is null)
            {
                directClient = new ClientConfig
                {
                    Name = "direct",
                    Protocol = "direct",
                    EnableTcp = true,
                    DialerTfo = true,
                    EnableUdp = true,
                    Mtu = 1492,
                };
                cfg.Clients.Add(directClient);
                directClientAdded = true;
            }
            var directClientName = directClient.Name;

            // Ensure a system DNS resolver exists for geolocation-!cn@cn local IP verification.
            ResolverConfig? systemResolver = null;
            ResolverConfig? remoteResolver = null;
            foreach (var d in cfg.Dns)
            {
                if (string.Equals(d.Type, "system", StringComparison.OrdinalIgnoreCase))
                    systemResolver ??= d;
                else
                    remoteResolver ??= d;
            }
            if (systemResolver is null)
            {
                systemResolver = new ResolverConfig { Name = "system", Type = "system" };
                cfg.Dns.Add(systemResolver);
                systemResolverAdded = true;
            }

            var routeNames = new HashSet<string>(cfg.Router.Routes.Count, StringComparer.Ordinal);
            foreach (var r in cfg.Router.Routes)
                routeNames.Add(r.Name);

            // 1) ads -> reject
            if (declaredDomains.Contains("category-ads-all") && !routeNames.Contains("ads"))
            {
                var adsRoute = new RouteConfig { Name = "ads", Client = "reject" };
                adsRoute.ToDomainSets.Add("category-ads-all");
                cfg.Router.Routes.Insert(0, adsRoute);
                routeNames.Add("ads");
                routesAdded++;
            }

            // 2) direct -> private + cn + private IP + CN GeoIP
            if (!routeNames.Contains("direct") &&
                (declaredDomains.Contains("private") || declaredDomains.Contains("cn") || declaredPrivatePrefix || hasGeoIp))
            {
                var directRoute = new RouteConfig
                {
                    Name = "direct",
                    Client = directClientName,
                    Resolver = remoteResolver?.Name ?? "",
                };
                if (declaredDomains.Contains("private"))
                    directRoute.ToDomainSets.Add("private");
                if (declaredDomains.Contains("cn"))
                    directRoute.ToDomainSets.Add("cn");
                if (declaredPrivatePrefix)
                    directRoute.ToPrefixSets.Add("private");
                if (hasGeoIp)
                    directRoute.ToGeoIpCountries.Add("CN");

                var insertAt = routeNames.Contains("ads") ? 1 : 0;
                cfg.Router.Routes.Insert(Math.Min(insertAt, cfg.Router.Routes.Count), directRoute);
                routeNames.Add("direct");
                routesAdded++;
            }

            // 3) cn-verify-ip -> geolocation-!cn@cn resolved via system DNS, direct if resolved IP is in CN
            if (declaredDomains.Contains("geolocation-!cn@cn") && hasGeoIp && !routeNames.Contains("cn-verify-ip"))
            {
                var verifyRoute = new RouteConfig
                {
                    Name = "cn-verify-ip",
                    Client = directClientName,
                    Resolver = systemResolver.Name,
                };
                verifyRoute.ToDomainSets.Add("geolocation-!cn@cn");
                verifyRoute.ToMatchedDomainExpectedGeoIpCountries.Add("CN");
                cfg.Router.Routes.Add(verifyRoute);
                routesAdded++;
            }
        }

        if (domainSetsApplied > 0 || prefixSetsApplied > 0 || routesAdded > 0 || geoIpSet || directClientAdded || systemResolverAdded)
            cfg.RaiseAnyChanged();

        return new RoutingApplyResult(domainSetsApplied, prefixSetsApplied, routesAdded, geoIpSet, directClientAdded, systemResolverAdded);
    }

    internal static IReadOnlyList<string> BuildCandidateUrls(string primaryUrl)
    {
        var list = new List<string>(3) { primaryUrl };
        if (!Uri.TryCreate(primaryUrl, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Host, "raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            return list;
        }

        var rawPath = uri.AbsolutePath.TrimStart('/');
        var parts = rawPath.Split('/', 4);
        if (parts.Length < 4 || parts.Any(string.IsNullOrEmpty))
            return list;

        var (owner, repo, branch, filePath) = (parts[0], parts[1], parts[2], parts[3]);
        if (string.Equals(owner, "Loyalsoldier", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(repo, "geoip", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(branch, "release", StringComparison.OrdinalIgnoreCase) &&
            !filePath.Contains('/') &&
            filePath.EndsWith(".mmdb", StringComparison.OrdinalIgnoreCase))
        {
            list.Add($"https://github.com/{owner}/{repo}/releases/latest/download/{filePath}");
        }

        list.Add($"https://cdn.jsdelivr.net/gh/{owner}/{repo}@{branch}/{filePath}");
        return list;
    }

    private static async Task<byte[]> DownloadBytesWithMirrorsAsync(
        string primaryUrl, IProgress<string>? progress, CancellationToken ct)
    {
        var candidates = BuildCandidateUrls(primaryUrl);
        Exception? lastError = null;

        for (var i = 0; i < candidates.Count; i++)
        {
            var url = candidates[i];
            try
            {
                progress?.Report(Loc.F("rules.downloadingHost", SafeHttp.DescribeHost(url)));
                using var response = await SafeHttp.SendAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                if (response.Content.Headers.ContentLength is > MaxRuleSetBytes)
                    throw new InvalidDataException("File is larger than 64 MB.");

                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var buffer = new MemoryStream();
                await AtomicFile.CopyAsync(source, buffer, MaxRuleSetBytes, ct);
                var bytes = buffer.ToArray();
                if (LooksLikeHtml(bytes) && i < candidates.Count - 1)
                {
                    Diag.Log($"RuleSetService: {SafeHttp.DescribeHost(url)} returned HTML, trying fallback mirror");
                    lastError = new InvalidDataException("The URL returned an HTML page, not a rule list.");
                    continue;
                }
                return bytes;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Diag.Exception($"RuleSetService.Download ({SafeHttp.DescribeHost(url)})", ex);
                lastError = ex;
            }
        }

        throw lastError ?? new HttpRequestException("Download failed.");
    }

    private static void UpsertLocked(RuleSetInfo info)
    {
        var idx = _sets.FindIndex(s =>
            string.Equals(s.Kind, info.Kind, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(s.Name, info.Name, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
            _sets[idx] = info;
        else
            _sets.Add(info);
    }

    // -----------------------------------------------------------------------
    // Binary format detection & validation
    // -----------------------------------------------------------------------

    public static bool LooksLikeGob(ReadOnlySpan<byte> data)
    {
        if (data.Length < GobMarker.Length + 4 || LooksLikeHtml(data))
            return false;
        var window = data.Slice(0, Math.Min(data.Length, 256));
        return window.IndexOf(GobMarker) >= 0;
    }

    public static bool IsValidMmdb(ReadOnlySpan<byte> data)
    {
        if (data.Length < MaxMindMarker.Length + 16)
            return false;
        var start = Math.Max(0, data.Length - 128 * 1024);
        return data.Slice(start).IndexOf(MaxMindMarker) >= 0;
    }

    private static bool LooksLikeHtml(ReadOnlySpan<byte> data)
    {
        var slice = data;
        if (slice.Length >= 3 && slice[0] == 0xEF && slice[1] == 0xBB && slice[2] == 0xBF)
            slice = slice.Slice(3);
        var i = 0;
        while (i < slice.Length && i < 64 && slice[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i >= slice.Length || slice[i] != (byte)'<')
            return false;
        var rest = slice.Slice(i);
        return StartsWithAsciiIgnoreCase(rest, "<!DOCTYPE"u8) || StartsWithAsciiIgnoreCase(rest, "<html"u8);
    }

    private static bool StartsWithAsciiIgnoreCase(ReadOnlySpan<byte> data, ReadOnlySpan<byte> prefix)
    {
        if (data.Length < prefix.Length)
            return false;
        for (var i = 0; i < prefix.Length; i++)
        {
            var a = data[i];
            var b = prefix[i];
            if (a != b && (a | 0x20) != (b | 0x20))
                return false;
        }
        return true;
    }

    // -----------------------------------------------------------------------
    // Text format normalization
    // -----------------------------------------------------------------------

    public static (string Text, int Count) NormalizeDomain(string raw, string format, string name, string source)
    {
        var rawSpan = raw.AsSpan();
        var detected = ScanDomainHeader(rawSpan, format, out var capacityHint);
        var sb = new StringBuilder(Math.Min(raw.Length + 256, 4 * 1024 * 1024));
        if (!capacityHint.IsEmpty)
            sb.Append(capacityHint).AppendLine();
        sb.Append("# ").AppendLine(name);
        if (source.Length > 0) sb.Append("# source: ").AppendLine(source);
        sb.Append("# updated: ").AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.Append("# format: ").Append(detected).AppendLine(" (normalized to shadowsocks-go text)");

        var count = 0;
        foreach (var rawLine in rawSpan.EnumerateLines())
        {
            var line = rawLine.TrimStart('\uFEFF').Trim();
            if (line.IsEmpty || line[0] is '#' or '!')
                continue;

            // Strip inline comments and v2ray @attribute suffixes (e.g. "domain:example.com @cn # note").
            // Preserve regexp patterns untouched except trailing comments preceded by whitespace.
            var isRegex = line.StartsWith("regexp:", StringComparison.Ordinal) || line.StartsWith("regex:", StringComparison.Ordinal);
            if (!isRegex)
            {
                var hash = line.IndexOf('#');
                if (hash >= 0)
                    line = line.Slice(0, hash).Trim();
                var space = line.IndexOfAny(' ', '\t');
                if (space >= 0)
                    line = line.Slice(0, space).Trim();
                if (line.IsEmpty)
                    continue;
            }

            string? kindPrefix = null;
            ReadOnlySpan<char> value = default;
            if (line.StartsWith("domain:", StringComparison.Ordinal))
            {
                kindPrefix = detected == "v2ray" ? "suffix" : "domain";
                value = line.Slice(7);
            }
            else if (line.StartsWith("suffix:", StringComparison.Ordinal))
            {
                kindPrefix = "suffix";
                value = line.Slice(7);
            }
            else if (line.StartsWith("full:", StringComparison.Ordinal))
            {
                if (detected == "v2ray")
                {
                    kindPrefix = "domain";
                    value = line.Slice(5);
                }
            }
            else if (line.StartsWith("keyword:", StringComparison.Ordinal))
            {
                kindPrefix = "keyword";
                value = line.Slice(8);
            }
            else if (line.StartsWith("regexp:", StringComparison.Ordinal))
            {
                kindPrefix = "regexp";
                value = line.Slice(7);
            }
            else if (line.StartsWith("regex:", StringComparison.Ordinal))
            {
                kindPrefix = "regexp";
                value = line.Slice(6);
            }
            else if (line.StartsWith("||", StringComparison.Ordinal))
            {
                var rest = line.Slice(2);
                var sep = rest.IndexOfAny("^/$|:");
                var host = (sep >= 0 ? rest.Slice(0, sep) : rest).Trim().TrimStart('.');
                if (IsPlainDomainHost(host))
                {
                    kindPrefix = "suffix";
                    value = host;
                }
            }
            else if (line[0] == '.')
            {
                var host = line.TrimStart('.');
                if (IsPlainDomainHost(host))
                {
                    kindPrefix = "suffix";
                    value = host;
                }
            }
            else if (line.StartsWith("*.", StringComparison.Ordinal))
            {
                var host = line.Slice(2).TrimStart('.');
                if (IsPlainDomainHost(host))
                {
                    kindPrefix = "suffix";
                    value = host;
                }
            }
            else if (IsPlainDomainHost(line))
            {
                kindPrefix = "suffix";
                value = line;
            }

            if (kindPrefix is null)
                continue;
            value = value.Trim();
            if (value.IsEmpty)
                continue;
            sb.Append(kindPrefix).Append(':').Append(value).AppendLine();
            count++;
        }

        return (sb.ToString(), count);
    }

    private static bool IsPlainDomainHost(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
            return false;
        foreach (var c in text)
        {
            if (!(char.IsLetterOrDigit(c) || c is '.' or '-' or '_'))
                return false;
        }
        return true;
    }

    private static string ScanDomainHeader(ReadOnlySpan<char> raw, string format, out ReadOnlySpan<char> capacityHint)
    {
        var needDetect = format is not ("v2ray" or "ssgo");
        var hasFull = false;
        var hasSuffix = false;
        var hasDomain = false;
        var hasSsgoHeader = false;
        capacityHint = default;

        foreach (var line in raw.EnumerateLines())
        {
            var t = line.TrimStart('\uFEFF').Trim();
            if (capacityHint.IsEmpty && t.StartsWith("# shadowsocks-go domain set capacity hint ", StringComparison.Ordinal))
            {
                capacityHint = t;
                if (!needDetect)
                    break;
            }
            if (!needDetect)
                continue;
            if (t.StartsWith("# shadowsocks-go domain set", StringComparison.Ordinal)) hasSsgoHeader = true;
            else if (t.StartsWith("full:", StringComparison.Ordinal) || t.StartsWith("regex:", StringComparison.Ordinal)) hasFull = true;
            else if (t.StartsWith("suffix:", StringComparison.Ordinal)) hasSuffix = true;
            else if (t.StartsWith("domain:", StringComparison.Ordinal)) hasDomain = true;
        }

        return !needDetect ? format
            : hasSsgoHeader ? "ssgo"
            : hasSuffix && !hasFull ? "ssgo"
            : hasFull ? "v2ray"
            : hasDomain ? "ssgo"
            : "v2ray";
    }

    public static (string Text, int Count) NormalizePrefix(string raw, string name, string source)
    {
        var sb = new StringBuilder(Math.Min(raw.Length + 256, 2 * 1024 * 1024));
        sb.Append("# ").AppendLine(name);
        if (source.Length > 0) sb.Append("# source: ").AppendLine(source);
        sb.Append("# updated: ").AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

        var count = 0;
        foreach (var rawLine in raw.AsSpan().EnumerateLines())
        {
            var line = rawLine.TrimStart('\uFEFF').Trim();
            if (line.IsEmpty || line[0] is '#' or '!')
                continue;
            var hash = line.IndexOf('#');
            if (hash >= 0)
                line = line.Slice(0, hash).Trim();
            var space = line.IndexOfAny(' ', '\t');
            var token = space >= 0 ? line.Slice(0, space) : line;
            if (!TryAppendNormalizedPrefix(sb, token))
                continue;
            count++;
        }
        return (sb.ToString(), count);
    }

    private static bool TryAppendNormalizedPrefix(StringBuilder sb, ReadOnlySpan<char> token)
    {
        if (token.IsEmpty)
            return false;

        var slash = token.IndexOf('/');
        if (slash >= 0)
        {
            if (slash == 0 || slash != token.LastIndexOf('/'))
                return false;
            if (!ConfigValidator.TryParseStrictIp(token.Slice(0, slash), out var parsed))
                return false;
            if (!int.TryParse(token.Slice(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var bits))
                return false;
            var max = parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
            if (bits < 0 || bits > max)
                return false;
            sb.Append(parsed).Append('/').Append(bits).AppendLine();
            return true;
        }

        if (!ConfigValidator.TryParseStrictIp(token, out var addr))
            return false;
        sb.Append(addr).Append('/').Append(addr.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128).AppendLine();
        return true;
    }
}
