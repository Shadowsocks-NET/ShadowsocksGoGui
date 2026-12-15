using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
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
    /// <summary>Source layout: "ssgo", "v2ray", "cidr" or "auto".</summary>
    public string Format { get; set; } = "auto";
    public string SourceUrl { get; set; } = "";
    public DateTime? LastUpdated { get; set; }
    public int Count { get; set; }
    public string LastError { get; set; } = "";

    [JsonIgnore]
    public string FileName => Path.Length > 0 ? System.IO.Path.GetFileName(Path) : Name + ".txt";
}

public sealed class RulePreset
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Kind { get; init; } = "domain";
    public string Format { get; init; } = "v2ray";
    public string Url { get; init; } = "";
    public string TitleZh { get; init; } = "";
    public string TitleEn { get; init; } = "";
    public string DescZh { get; init; } = "";
    public string DescEn { get; init; } = "";
}

/// <summary>Global library of domain sets and prefix sets, shared by every profile.</summary>
public static class RuleSetService
{
    /// <summary>Upper bound for a downloaded rule set.</summary>
    private const long MaxRuleSetBytes = 64L * 1024 * 1024;

    private static List<RuleSetInfo> _sets = new();
    private static bool _loaded;
    public static event EventHandler? Changed;

    public static IReadOnlyList<RulePreset> Catalog { get; } = BuildCatalog();

    private static IReadOnlyList<RulePreset> BuildCatalog()
    {
        const string v2 = "https://raw.githubusercontent.com/Loyalsoldier/v2ray-rules-dat/release/";
        const string ip = "https://raw.githubusercontent.com/Loyalsoldier/geoip/release/text/";
        return new[]
        {
            new RulePreset { Id = "ads", Name = "ads", Kind = "domain", Format = "v2ray", Url = v2 + "reject-list.txt",
                TitleZh = "广告与追踪域名", TitleEn = "Ads & trackers",
                DescZh = "来自 Loyalsoldier/v2ray-rules-dat 的 reject-list，适合路由到 reject。",
                DescEn = "Loyalsoldier/v2ray-rules-dat reject-list, typically routed to reject." },
            new RulePreset { Id = "cn", Name = "cn", Kind = "domain", Format = "v2ray", Url = v2 + "direct-list.txt",
                TitleZh = "中国大陆域名", TitleEn = "China domains",
                DescZh = "国内直连常用域名集合（direct-list）。",
                DescEn = "China direct-connection domain list (direct-list)." },
            new RulePreset { Id = "proxy", Name = "proxy", Kind = "domain", Format = "v2ray", Url = v2 + "proxy-list.txt",
                TitleZh = "需要代理的域名", TitleEn = "Proxied domains",
                DescZh = "常见需要走代理的域名集合（proxy-list）。",
                DescEn = "Commonly proxied domains (proxy-list)." },
            new RulePreset { Id = "gfw", Name = "gfw", Kind = "domain", Format = "v2ray", Url = v2 + "gfw.txt",
                TitleZh = "GFW 域名", TitleEn = "GFW domains",
                DescZh = "gfw.txt 域名集合。",
                DescEn = "Domain list from gfw.txt." },
            new RulePreset { Id = "greatfire", Name = "greatfire", Kind = "domain", Format = "v2ray", Url = v2 + "greatfire.txt",
                TitleZh = "GreatFire 域名", TitleEn = "GreatFire domains",
                DescZh = "GreatFire 测试清单中的域名。",
                DescEn = "Domains from the GreatFire test list." },
            new RulePreset { Id = "apple-cn", Name = "apple-cn", Kind = "domain", Format = "v2ray", Url = v2 + "apple-cn.txt",
                TitleZh = "Apple 中国域名", TitleEn = "Apple China domains",
                DescZh = "Apple 在中国大陆可直连的域名。",
                DescEn = "Apple domains that work directly in mainland China." },
            new RulePreset { Id = "google-cn", Name = "google-cn", Kind = "domain", Format = "v2ray", Url = v2 + "google-cn.txt",
                TitleZh = "Google 中国域名", TitleEn = "Google China domains",
                DescZh = "Google 在中国大陆可直连的域名。",
                DescEn = "Google domains that work directly in mainland China." },

            new RulePreset { Id = "cn-ip", Name = "cn-ip", Kind = "prefix", Format = "cidr", Url = ip + "cn.txt",
                TitleZh = "中国大陆 IP", TitleEn = "China IP ranges",
                DescZh = "中国大陆 IPv4/IPv6 网段，适合直连。",
                DescEn = "Mainland China IPv4/IPv6 ranges, usually routed direct." },
            new RulePreset { Id = "private-ip", Name = "private-ip", Kind = "prefix", Format = "cidr", Url = ip + "private.txt",
                TitleZh = "私有 / 内网 IP", TitleEn = "Private / LAN IP",
                DescZh = "RFC 1918 等私有网段。",
                DescEn = "RFC 1918 and other private ranges." },
            new RulePreset { Id = "cloudflare-ip", Name = "cloudflare-ip", Kind = "prefix", Format = "cidr", Url = ip + "cloudflare.txt",
                TitleZh = "Cloudflare IP", TitleEn = "Cloudflare IP",
                DescZh = "Cloudflare 的 IPv4/IPv6 网段。",
                DescEn = "Cloudflare IPv4/IPv6 ranges." },
            new RulePreset { Id = "google-ip", Name = "google-ip", Kind = "prefix", Format = "cidr", Url = ip + "google.txt",
                TitleZh = "Google IP", TitleEn = "Google IP",
                DescZh = "Google 的 IPv4/IPv6 网段。",
                DescEn = "Google IPv4/IPv6 ranges." },
            new RulePreset { Id = "telegram-ip", Name = "telegram-ip", Kind = "prefix", Format = "cidr", Url = ip + "telegram.txt",
                TitleZh = "Telegram IP", TitleEn = "Telegram IP",
                DescZh = "Telegram 的 IPv4/IPv6 网段。",
                DescEn = "Telegram IPv4/IPv6 ranges." },
            new RulePreset { Id = "netflix-ip", Name = "netflix-ip", Kind = "prefix", Format = "cidr", Url = ip + "netflix.txt",
                TitleZh = "Netflix IP", TitleEn = "Netflix IP",
                DescZh = "Netflix 使用的网段。",
                DescEn = "Ranges used by Netflix." },
        };
    }

    public static IReadOnlyList<RuleSetInfo> All()
    {
        if (!_loaded)
            Reload();
        return _sets;
    }

    public static IReadOnlyList<RuleSetInfo> ForKind(string kind) =>
        All().Where(s => s.Kind == kind).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public static RuleSetInfo? Find(string kind, string name) =>
        All().FirstOrDefault(s => s.Kind == kind && s.Name == name);

    public static void Reload()
    {
        AppPaths.EnsureCreated();
        try
        {
            if (File.Exists(AppPaths.RuleLibraryFile))
            {
                var text = File.ReadAllText(AppPaths.RuleLibraryFile);
                var wrapper = JsonSerializer.Deserialize<LibraryFile>(text);
                _sets = wrapper?.Sets ?? new List<RuleSetInfo>();
            }
            else
            {
                _sets = new List<RuleSetInfo>();
            }
        }
        catch
        {
            _sets = new List<RuleSetInfo>();
        }
        _loaded = true;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private sealed class LibraryFile
    {
        public List<RuleSetInfo> Sets { get; set; } = new();
    }

    public static void Save()
    {
        AppPaths.EnsureCreated();
        var json = JsonSerializer.Serialize(new LibraryFile { Sets = _sets },
            new JsonSerializerOptions { WriteIndented = true });
        AtomicFile.WriteAllText(AppPaths.RuleLibraryFile, json);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static RuleSetInfo CreateEmpty(string kind, string name, string format = "auto")
    {
        var unique = UniqueName(kind, name);
        var info = new RuleSetInfo
        {
            Name = unique,
            Kind = kind,
            Format = format,
            Path = PathFor(kind, unique),
            Count = 0,
        };
        Directory.CreateDirectory(kind == "domain" ? AppPaths.DomainRulesDir : AppPaths.PrefixRulesDir);
        AtomicFile.WriteAllText(info.Path, $"# {unique}\n# empty rule set\n");
        _sets.Add(info);
        Save();
        return info;
    }

    public static string UniqueName(string kind, string baseName)
    {
        var name = Regex.Replace(baseName.Trim(), @"[^A-Za-z0-9._\-!@]+", "-").Trim('-', '.');
        if (name.Length == 0) name = kind;
        if (Find(kind, name) is null) return name;
        for (var i = 2; i < 1000; i++)
        {
            var candidate = $"{name}-{i}";
            if (Find(kind, candidate) is null) return candidate;
        }
        return name + "-" + Guid.NewGuid().ToString("N")[..4];
    }

    public static string PathFor(string kind, string name) =>
        Path.Combine(kind == "domain" ? AppPaths.DomainRulesDir : AppPaths.PrefixRulesDir, name + ".txt");

    public static async Task<(bool Ok, string Message)> DownloadAsync(
        RuleSetInfo info, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(info.SourceUrl))
            return (false, "No source URL.");
        if (!SafeHttp.TryParseHttps(info.SourceUrl, out _, out _))
        {
            info.LastError = Loc.T("rules.httpsOnly");
            Save();
            return (false, info.LastError);
        }
        try
        {
            progress?.Report(Loc.F("rules.downloadingHost", SafeHttp.DescribeHost(info.SourceUrl)));

            // Stream with a hard limit. GetStringAsync buffered the whole body first, so checking
            // the length afterwards protected nothing.
            using var response = await SafeHttp.SendAsync(
                info.SourceUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaxRuleSetBytes)
                return (false, "Rule set is larger than 64 MB.");

            string text;
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var buffer = new MemoryStream())
            {
                await AtomicFile.CopyAsync(source, buffer, MaxRuleSetBytes, ct);
                text = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            }

            var firstLine = text.Length > 200 ? text[..200].TrimStart() : text.TrimStart();
            if (firstLine.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
                firstLine.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
                return (false, "The URL returned an HTML page, not a rule list.");

            var format = info.Format;
            var normalized = info.Kind == "domain"
                ? NormalizeDomain(text, format, info.Name, PrivacyText.SourceLabel(info.SourceUrl))
                : NormalizePrefix(text, info.Name, PrivacyText.SourceLabel(info.SourceUrl));

            Directory.CreateDirectory(info.Kind == "domain" ? AppPaths.DomainRulesDir : AppPaths.PrefixRulesDir);
            AtomicFile.WriteAllText(info.Path, normalized.Text);

            info.Count = normalized.Count;
            info.LastUpdated = DateTime.Now;
            info.LastError = "";
            if (!_sets.Any(s => s.Kind == info.Kind && s.Name == info.Name))
                _sets.Add(info);
            Save();
            return (true, Loc.F("rules.entriesCount", normalized.Count));
        }
        catch (Exception ex)
        {
            info.LastError = ex.Message;
            Save();
            return (false, ex.Message);
        }
    }

    public static async Task<(bool Ok, string Message)> ImportAsync(
        string kind, string name, string sourceFile, string format, CancellationToken ct = default)
    {
        try
        {
            var text = await File.ReadAllTextAsync(sourceFile, ct);
            var unique = UniqueName(kind, name);
            var info = new RuleSetInfo
            {
                Name = unique,
                Kind = kind,
                Format = format,
                Path = PathFor(kind, unique),
            };
            var normalized = kind == "domain"
                ? NormalizeDomain(text, format, unique, Path.GetFileName(sourceFile))
                : NormalizePrefix(text, unique, Path.GetFileName(sourceFile));
            AtomicFile.WriteAllText(info.Path, normalized.Text);
            info.Count = normalized.Count;
            info.LastUpdated = DateTime.Now;
            _sets.RemoveAll(s => s.Kind == kind && s.Name == unique);
            _sets.Add(info);
            Save();
            return (true, Loc.F("rules.entriesCount", normalized.Count));
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static bool Delete(RuleSetInfo info)
    {
        _sets.RemoveAll(s => s.Kind == info.Kind && s.Name == info.Name);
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
            var sb = new StringBuilder();
            var lines = 0;
            foreach (var line in File.ReadLines(info.Path))
            {
                if (lines >= maxLines) { sb.AppendLine("…"); break; }
                if (line.Trim().Length == 0) continue;
                if (line.StartsWith('#')) { sb.AppendLine(line); continue; }
                sb.AppendLine(line);
                lines++;
            }
            return sb.ToString();
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    // -----------------------------------------------------------------------
    // Format normalization
    // -----------------------------------------------------------------------

    public static (string Text, int Count) NormalizeDomain(string raw, string format, string name, string source)
    {
        var lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var detected = DetectDomainFormat(lines, format);
        var sb = new StringBuilder();
        sb.AppendLine("# " + name);
        if (source.Length > 0) sb.AppendLine("# source: " + source);
        sb.AppendLine("# updated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("# format: " + detected + " (normalized to shadowsocks-go text)");

        var count = 0;
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('!')) continue;

            string? rule = null;
            if (line.StartsWith("domain:", StringComparison.Ordinal))
                rule = detected == "v2ray" ? "suffix:" + line[7..] : line;
            else if (line.StartsWith("suffix:", StringComparison.Ordinal))
                rule = line;
            else if (line.StartsWith("full:", StringComparison.Ordinal))
                rule = detected == "v2ray" ? "domain:" + line[5..] : null;
            else if (line.StartsWith("keyword:", StringComparison.Ordinal) || line.StartsWith("regexp:", StringComparison.Ordinal))
                rule = line;
            else if (line.StartsWith("regex:", StringComparison.Ordinal))
                rule = "regexp:" + line[6..];
            else if (line.StartsWith("||", StringComparison.Ordinal))
            {
                var host = line[2..].TrimEnd('^', '/', '|').Split('^')[0];
                if (host.Length > 0) rule = "suffix:" + host;
            }
            else if (line.StartsWith('.'))
                rule = "suffix:" + line[1..];
            else if (line.StartsWith("*.", StringComparison.Ordinal))
                rule = "suffix:" + line[2..];
            else if (line.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_'))
                rule = "suffix:" + line;

            if (rule is null) continue;
            var value = rule[(rule.IndexOf(':') + 1)..].Trim();
            if (value.Length == 0) continue;
            sb.AppendLine(rule);
            count++;
        }

        return (sb.ToString(), count);
    }

    private static string DetectDomainFormat(string[] lines, string format)
    {
        if (format is "v2ray" or "ssgo") return format;
        var hasFull = false;
        var hasSuffix = false;
        var hasDomain = false;
        foreach (var l in lines)
        {
            var t = l.Trim();
            if (t.StartsWith("full:", StringComparison.Ordinal) || t.StartsWith("regex:", StringComparison.Ordinal)) hasFull = true;
            else if (t.StartsWith("suffix:", StringComparison.Ordinal)) hasSuffix = true;
            else if (t.StartsWith("domain:", StringComparison.Ordinal)) hasDomain = true;
        }
        if (hasSuffix && !hasFull) return "ssgo";
        if (hasFull) return "v2ray";
        if (hasDomain) return "ssgo"; // ambiguous: keep ss-go exact-match semantics when no other hint exists
        return "v2ray";
    }

    public static (string Text, int Count) NormalizePrefix(string raw, string name, string source)
    {
        var lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder();
        sb.AppendLine("# " + name);
        if (source.Length > 0) sb.AppendLine("# source: " + source);
        sb.AppendLine("# updated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

        var count = 0;
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('!')) continue;
            var token = line.Split(' ', '\t')[0];
            var prefix = NormalizePrefixText(token);
            if (prefix is null) continue;
            sb.AppendLine(prefix);
            count++;
        }
        return (sb.ToString(), count);
    }

    private static string? NormalizePrefixText(string token)
    {
        try
        {
            if (token.Contains('/'))
            {
                var parts = token.Split('/');
                var parsed = IPAddress.Parse(parts[0]);
                var bits = int.Parse(parts[1]);
                var max = parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
                if (bits < 0 || bits > max) return null;
                return $"{parsed}/{bits}";
            }
            var addr = IPAddress.Parse(token);
            return $"{addr}/{(addr.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128)}";
        }
        catch
        {
            return null;
        }
    }
}


