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

    /// <summary>Replaces every occurrence of a secret (usually the subscription URL) in text.</summary>
    public static string Scrub(string secret, string text)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(text))
            return text;
        return text.Replace(secret, RedactUrl(secret), StringComparison.Ordinal);
    }

    // zap's console encoder emits either JSON ("targetAddress":"host:port") or
    // key=value pairs (targetAddress=host:port) depending on the encoder config.
    private static readonly Regex TargetAddress = new(
        @"(?<prefix>""?targetAddress""?\s*[:=]\s*)(?:""[^""]*""|[^\s,}]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex Username = new(
        @"(?<prefix>""?username""?\s*[:=]\s*)(?:""[^""]*""|[^\s,}]+)",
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
