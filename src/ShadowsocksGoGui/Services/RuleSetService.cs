using System;
using System.Collections.Generic;
using System.Globalization;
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

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };
    private static List<RuleSetInfo> _sets = new();
    private static bool _loaded;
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

    private static void EnsureLoaded()
    {
        var needsLoad = false;
        lock (Gate)
            needsLoad = !_loaded;
        if (needsLoad)
            Reload();
    }

    public static IReadOnlyList<RuleSetInfo> All()
    {
        EnsureLoaded();
        lock (Gate)
            return _sets.ToArray();
    }

    public static IReadOnlyList<RuleSetInfo> ForKind(string kind) =>
        All().Where(s => s.Kind == kind).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public static RuleSetInfo? Find(string kind, string name) =>
        All().FirstOrDefault(s =>
            string.Equals(s.Kind, kind, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    public static void Reload()
    {
        AppPaths.EnsureCreated();
        List<RuleSetInfo>? loaded = null;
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
            loaded = new List<RuleSetInfo>();
        }

        lock (Gate)
        {
            _sets = loaded ?? new List<RuleSetInfo>();
            _loadError = loaded is null ? error : "";
            _loaded = true;
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static List<RuleSetInfo>? TryReadLibrary(string path, out string error)
    {
        error = "";
        try
        {
            var text = File.ReadAllText(path);
            var wrapper = JsonSerializer.Deserialize<LibraryFile>(text);
            return wrapper?.Sets ?? new List<RuleSetInfo>();
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Diag.Exception($"RuleSetService.TryReadLibrary({Path.GetFileName(path)})", ex);
            return null;
        }
    }

    private sealed class LibraryFile
    {
        public List<RuleSetInfo> Sets { get; set; } = new();
    }

    public static void Save()
    {
        EnsureLoaded();
        string json;
        lock (Gate)
        {
            if (_loadError.Length > 0)
                return;
            json = JsonSerializer.Serialize(new LibraryFile { Sets = _sets }, WriteOptions);
        }
        AppPaths.EnsureCreated();
        AtomicFile.WriteAllText(AppPaths.RuleLibraryFile, json);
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
            Path = PathFor(kind, unique),
            Count = 0,
        };
        Directory.CreateDirectory(kind == "domain" ? AppPaths.DomainRulesDir : AppPaths.PrefixRulesDir);
        AtomicFile.WriteAllText(info.Path, $"# {unique}\n# empty rule set\n");
        AppPaths.RestrictFile(info.Path);
        lock (Gate)
            _sets.Add(info);
        Save();
        return info;
    }

    public static string UniqueName(string kind, string baseName)
    {
        EnsureLoaded();
        var name = Regex.Replace(baseName.Trim(), @"[^A-Za-z0-9._\-!@]+", "-").Trim('-', '.');
        name = AppPaths.SanitizeFileName(name.Length == 0 ? kind : name);
        if (Find(kind, name) is null) return name;
        for (var i = 2; i < 1000; i++)
        {
            var candidate = $"{name}-{i}";
            if (Find(kind, candidate) is null) return candidate;
        }
        return name + "-" + Guid.NewGuid().ToString("N")[..4];
    }

    public static string PathFor(string kind, string name) =>
        Path.Combine(kind == "domain" ? AppPaths.DomainRulesDir : AppPaths.PrefixRulesDir,
            AppPaths.SanitizeFileName(name) + ".txt");

    public static async Task<(bool Ok, string Message)> DownloadAsync(
        RuleSetInfo info, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        EnsureLoaded();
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
            if (response.Content.Headers.ContentLength is > MaxRuleSetBytes)
            {
                info.LastError = "Rule set is larger than 64 MB.";
                Save();
                return (false, info.LastError);
            }

            string text;
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var buffer = new MemoryStream())
            {
                await AtomicFile.CopyAsync(source, buffer, MaxRuleSetBytes, ct);
                text = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            }

            var trimmedStart = text.TrimStart('\uFEFF').TrimStart();
            var firstLine = trimmedStart.Length > 200 ? trimmedStart[..200] : trimmedStart;
            if (firstLine.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
                firstLine.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
            {
                info.LastError = "The URL returned an HTML page, not a rule list.";
                Save();
                return (false, info.LastError);
            }

            var format = info.Format;
            var normalized = info.Kind == "domain"
                ? NormalizeDomain(text, format, info.Name, PrivacyText.SourceLabel(info.SourceUrl))
                : NormalizePrefix(text, info.Name, PrivacyText.SourceLabel(info.SourceUrl));

            if (string.IsNullOrWhiteSpace(info.Path))
                info.Path = PathFor(info.Kind, info.Name);
            Directory.CreateDirectory(info.Kind == "domain" ? AppPaths.DomainRulesDir : AppPaths.PrefixRulesDir);
            AtomicFile.WriteAllText(info.Path, normalized.Text);
            AppPaths.RestrictFile(info.Path);

            lock (Gate)
            {
                info.Count = normalized.Count;
                info.LastUpdated = DateTime.Now;
                info.LastError = "";
                if (!_sets.Any(s =>
                        string.Equals(s.Kind, info.Kind, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(s.Name, info.Name, StringComparison.OrdinalIgnoreCase)))
                    _sets.Add(info);
            }
            Save();
            return (true, Loc.F("rules.entriesCount", normalized.Count));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var scrubbed = PrivacyText.Scrub(info.SourceUrl, ex.Message);
            info.LastError = scrubbed;
            Save();
            return (false, scrubbed);
        }
    }

    public static async Task<(bool Ok, string Message)> ImportAsync(
        string kind, string name, string sourceFile, string format, CancellationToken ct = default)
    {
        EnsureLoaded();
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
            AppPaths.RestrictFile(info.Path);
            info.Count = normalized.Count;
            info.LastUpdated = DateTime.Now;
            lock (Gate)
            {
                _sets.RemoveAll(s =>
                    string.Equals(s.Kind, kind, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(s.Name, unique, StringComparison.OrdinalIgnoreCase));
                _sets.Add(info);
            }
            Save();
            return (true, Loc.F("rules.entriesCount", normalized.Count));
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
                if (line.Trim().Length == 0) continue;
                totalLines++;
                if (line.StartsWith('#')) { sb.AppendLine(line); continue; }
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
            var line = rawLine.TrimStart('\uFEFF').Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('!')) continue;

            // Strip inline comments and v2ray @attribute suffixes (e.g. "domain:example.com @cn # note").
            // Preserve regexp patterns untouched except trailing comments preceded by whitespace.
            var isRegex = line.StartsWith("regexp:", StringComparison.Ordinal) || line.StartsWith("regex:", StringComparison.Ordinal);
            if (!isRegex)
            {
                var hash = line.IndexOf('#');
                if (hash >= 0)
                    line = line[..hash].Trim();
                var space = line.IndexOfAny([' ', '\t']);
                if (space >= 0)
                    line = line[..space].Trim();
                if (line.Length == 0) continue;
            }

            string? kindPrefix = null;
            string? value = null;
            if (line.StartsWith("domain:", StringComparison.Ordinal))
            {
                kindPrefix = detected == "v2ray" ? "suffix" : "domain";
                value = line[7..];
            }
            else if (line.StartsWith("suffix:", StringComparison.Ordinal))
            {
                kindPrefix = "suffix";
                value = line[7..];
            }
            else if (line.StartsWith("full:", StringComparison.Ordinal))
            {
                if (detected == "v2ray")
                {
                    kindPrefix = "domain";
                    value = line[5..];
                }
            }
            else if (line.StartsWith("keyword:", StringComparison.Ordinal))
            {
                kindPrefix = "keyword";
                value = line[8..];
            }
            else if (line.StartsWith("regexp:", StringComparison.Ordinal))
            {
                kindPrefix = "regexp";
                value = line[7..];
            }
            else if (line.StartsWith("regex:", StringComparison.Ordinal))
            {
                kindPrefix = "regexp";
                value = line[6..];
            }
            else if (line.StartsWith("||", StringComparison.Ordinal))
            {
                var rest = line[2..];
                var sep = rest.IndexOfAny(['^', '/', '$', '|', ':']);
                var host = (sep >= 0 ? rest[..sep] : rest).Trim().TrimStart('.');
                if (host.Length > 0 && IsPlainDomainHost(host))
                {
                    kindPrefix = "suffix";
                    value = host;
                }
            }
            else if (line.StartsWith('.'))
            {
                var host = line.TrimStart('.');
                if (host.Length > 0 && IsPlainDomainHost(host))
                {
                    kindPrefix = "suffix";
                    value = host;
                }
            }
            else if (line.StartsWith("*.", StringComparison.Ordinal))
            {
                var host = line[2..].TrimStart('.');
                if (host.Length > 0 && IsPlainDomainHost(host))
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

            if (kindPrefix is null || value is null) continue;
            value = value.Trim();
            if (value.Length == 0) continue;
            sb.Append(kindPrefix).Append(':').AppendLine(value);
            count++;
        }

        return (sb.ToString(), count);
    }

    private static bool IsPlainDomainHost(string text)
    {
        foreach (var c in text)
        {
            if (!(char.IsLetterOrDigit(c) || c is '.' or '-' or '_'))
                return false;
        }
        return text.Length > 0;
    }

    private static string DetectDomainFormat(string[] lines, string format)
    {
        if (format is "v2ray" or "ssgo") return format;
        var hasFull = false;
        var hasSuffix = false;
        var hasDomain = false;
        foreach (var l in lines)
        {
            var t = l.TrimStart('\uFEFF').Trim();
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
            var line = rawLine.TrimStart('\uFEFF').Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('!')) continue;
            var hash = line.IndexOf('#');
            if (hash >= 0)
                line = line[..hash].Trim();
            var space = line.IndexOfAny([' ', '\t']);
            var token = space >= 0 ? line[..space] : line;
            var prefix = NormalizePrefixText(token);
            if (prefix is null) continue;
            sb.AppendLine(prefix);
            count++;
        }
        return (sb.ToString(), count);
    }

    private static string? NormalizePrefixText(string token)
    {
        if (string.IsNullOrEmpty(token))
            return null;

        var slash = token.IndexOf('/');
        if (slash >= 0)
        {
            if (slash == 0 || slash != token.LastIndexOf('/'))
                return null;
            if (!ConfigValidator.TryParseStrictIp(token[..slash], out var parsed))
                return null;
            if (!int.TryParse(token[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var bits))
                return null;
            var max = parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
            if (bits < 0 || bits > max)
                return null;
            return $"{parsed}/{bits}";
        }

        if (!ConfigValidator.TryParseStrictIp(token, out var addr))
            return null;
        return $"{addr}/{(addr.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128)}";
    }
}


