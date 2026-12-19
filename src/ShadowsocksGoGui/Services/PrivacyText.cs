using System;
using System.IO;
using System.Text.RegularExpressions;

namespace ShadowsocksGoGui.Services;

/// <summary>
/// Display helpers for values that may contain bearer tokens: subscription URLs,
/// signed rule-set URLs, and core log fields that reveal browsing destinations.
/// </summary>
public static class PrivacyText
{
    /// <summary>Returns a URL with the path and query hidden, e.g. https://example.com/….</summary>
    public static string RedactUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return "(invalid URL)";

        var path = uri.AbsolutePath.Length > 1 ? "/…" : "";
        var query = uri.Query.Length > 0 ? "?…" : "";
        var port = uri.IsDefaultPort ? "" : ":" + uri.Port;
        return $"{uri.Scheme}://{uri.Host}{port}{path}{query}";
    }

    /// <summary>
    /// Host of an http(s) URL, or just the file name of a local path. Used for rule-set
    /// "source" labels so signed query strings never reach disk.
    /// </summary>
    public static string SourceLabel(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return "";
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            return uri.Host;
        return Path.GetFileName(source);
    }

    private static readonly Regex AnyHttpUrl = new(
        @"https?://[^\s""'<>]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Replaces every occurrence of a secret (usually the subscription URL) in text.</summary>
    public static string Scrub(string secret, string text)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(text))
            return text;

        var redacted = RedactUrl(secret);
        var result = text.Replace(secret, redacted, StringComparison.Ordinal);
        var trimmed = secret.Trim();
        if (trimmed.Length > 0 && !string.Equals(trimmed, secret, StringComparison.Ordinal))
            result = result.Replace(trimmed, redacted, StringComparison.Ordinal);
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            var canonical = uri.AbsoluteUri;
            if (!string.Equals(canonical, secret, StringComparison.Ordinal))
                result = result.Replace(canonical, redacted, StringComparison.Ordinal);
        }

        // Also redact any redirected or canonicalized HTTP(S) URLs present in the error message.
        return AnyHttpUrl.Replace(result, static match =>
        {
            var raw = match.Value.TrimEnd('.', ',', ';', ')', ']', '\'');
            var trailing = match.Value[raw.Length..];
            return RedactUrl(raw) + trailing;
        });
    }

    // zap's console encoder emits either JSON ("targetAddress":"host:port") or
    // key=value pairs (targetAddress=host:port) depending on the encoder config.
    private static readonly Regex TargetAddress = new(
        @"(?<prefix>""?targetAddress""?\s*[:=]\s*)(?:""(?:\\.|[^""\\])*""|[^\s,}]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex Username = new(
        @"(?<prefix>""?username""?\s*[:=]\s*)(?:""(?:\\.|[^""\\])*""|[^\s,}]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Removes destination host names and usernames from a core log line.</summary>
    public static string RedactLogLine(string line)
    {
        if (string.IsNullOrEmpty(line))
            return line;
        line = TargetAddress.Replace(line, "${prefix}<redacted>");
        line = Username.Replace(line, "${prefix}<redacted>");
        return line;
    }
}
