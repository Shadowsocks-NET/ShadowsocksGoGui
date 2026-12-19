using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace ShadowsocksGoGui.Services;

public enum ConfigDiffKind
{
    Added,
    Removed,
    Changed,
}

public sealed record ConfigDiffItem(
    string Path,
    string DisplayPath,
    ConfigDiffKind Kind,
    string? Before,
    string? After);

/// <summary>
/// Computes redacted field-level differences between two serialized shadowsocks-go JSON configs
/// so the UI can show exactly what changed since the running core started.
/// </summary>
public static class ConfigDiff
{
    private const int MaxValueLength = 96;

    private static readonly HashSet<string> SensitiveKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "psk",
        "upsk",
        "ipsks",
        "password",
        "secretpath",
        "key",
        "privatekey",
        "certpem",
        "keypem",
        "echkeys",
        "token",
    };

    public static IReadOnlyList<ConfigDiffItem> Compute(string? beforeJson, string? afterJson)
    {
        if (string.IsNullOrEmpty(beforeJson) && string.IsNullOrEmpty(afterJson))
            return Array.Empty<ConfigDiffItem>();
        if (string.Equals(beforeJson, afterJson, StringComparison.Ordinal))
            return Array.Empty<ConfigDiffItem>();

        try
        {
            using var beforeDoc = string.IsNullOrWhiteSpace(beforeJson) ? null : JsonDocument.Parse(beforeJson);
            using var afterDoc = string.IsNullOrWhiteSpace(afterJson) ? null : JsonDocument.Parse(afterJson);

            var results = new List<ConfigDiffItem>();
            if (beforeDoc is null && afterDoc is not null)
            {
                results.Add(new ConfigDiffItem("", "(root)", ConfigDiffKind.Added, null, Summarize(afterDoc.RootElement, false)));
                return results;
            }
            if (beforeDoc is not null && afterDoc is null)
            {
                results.Add(new ConfigDiffItem("", "(root)", ConfigDiffKind.Removed, Summarize(beforeDoc.RootElement, false), null));
                return results;
            }

            DiffElements(beforeDoc!.RootElement, afterDoc!.RootElement, "", "", sensitive: false, results);
            return results;
        }
        catch
        {
            return new[]
            {
                new ConfigDiffItem("", "(config)", ConfigDiffKind.Changed, null, null),
            };
        }
    }

    public static bool MatchesPathOrDescendant(IReadOnlyCollection<string> changedPaths, string path)
    {
        if (changedPaths.Count == 0 || string.IsNullOrEmpty(path))
            return false;
        foreach (var changed in changedPaths)
        {
            if (string.Equals(changed, path, StringComparison.Ordinal))
                return true;
            if (changed.Length > path.Length &&
                changed.StartsWith(path, StringComparison.Ordinal) &&
                changed[path.Length] is '.' or '[')
                return true;
        }
        return false;
    }

    public static string FormatSummary(
        IReadOnlyList<ConfigDiffItem> diffs,
        Func<int, string, string> formatLine,
        Func<int, string> formatMore,
        int maxInline = 3)
    {
        if (diffs.Count == 0)
            return "";
        var take = Math.Min(diffs.Count, Math.Max(1, maxInline));
        var parts = new string[take];
        for (var i = 0; i < take; i++)
            parts[i] = diffs[i].DisplayPath;
        var list = string.Join(", ", parts);
        if (diffs.Count > take)
            list += " " + formatMore(diffs.Count - take);
        return formatLine(diffs.Count, list);
    }

    private static void DiffElements(
        JsonElement before,
        JsonElement after,
        string path,
        string displayPath,
        bool sensitive,
        List<ConfigDiffItem> results)
    {
        if (before.ValueKind != after.ValueKind)
        {
            results.Add(new ConfigDiffItem(
                path,
                displayPath.Length > 0 ? displayPath : "(root)",
                ConfigDiffKind.Changed,
                Summarize(before, sensitive),
                Summarize(after, sensitive)));
            return;
        }

        switch (before.ValueKind)
        {
            case JsonValueKind.Object:
                DiffObjects(before, after, path, displayPath, sensitive, results);
                break;

            case JsonValueKind.Array:
                DiffArrays(before, after, path, displayPath, sensitive, results);
                break;

            default:
                if (!ScalarEquals(before, after))
                {
                    results.Add(new ConfigDiffItem(
                        path,
                        displayPath.Length > 0 ? displayPath : "(root)",
                        ConfigDiffKind.Changed,
                        Summarize(before, sensitive),
                        Summarize(after, sensitive)));
                }
                break;
        }
    }

    private static void DiffObjects(
        JsonElement before,
        JsonElement after,
        string path,
        string displayPath,
        bool sensitive,
        List<ConfigDiffItem> results)
    {
        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in before.EnumerateObject())
            if (seen.Add(prop.Name))
                keys.Add(prop.Name);
        foreach (var prop in after.EnumerateObject())
            if (seen.Add(prop.Name))
                keys.Add(prop.Name);

        foreach (var key in keys)
        {
            var hasBefore = before.TryGetProperty(key, out var bv);
            var hasAfter = after.TryGetProperty(key, out var av);
            var childPath = path.Length == 0 ? key : path + "." + key;
            var childDisplay = displayPath.Length == 0 ? key : displayPath + "." + key;
            var childSensitive = sensitive || SensitiveKeys.Contains(key);

            if (hasBefore && hasAfter)
            {
                DiffElements(bv, av, childPath, childDisplay, childSensitive, results);
            }
            else if (hasAfter)
            {
                results.Add(new ConfigDiffItem(childPath, childDisplay, ConfigDiffKind.Added, null, Summarize(av, childSensitive)));
            }
            else if (hasBefore)
            {
                results.Add(new ConfigDiffItem(childPath, childDisplay, ConfigDiffKind.Removed, Summarize(bv, childSensitive), null));
            }
        }
    }

    private static void DiffArrays(
        JsonElement before,
        JsonElement after,
        string path,
        string displayPath,
        bool sensitive,
        List<ConfigDiffItem> results)
    {
        var beforeLen = before.GetArrayLength();
        var afterLen = after.GetArrayLength();
        var max = Math.Max(beforeLen, afterLen);

        for (var i = 0; i < max; i++)
        {
            var idx = i.ToString(CultureInfo.InvariantCulture);
            var itemPath = $"{path}[{idx}]";

            if (i < beforeLen && i < afterLen)
            {
                var bv = before[i];
                var av = after[i];
                var label = TryGetItemLabel(av) ?? TryGetItemLabel(bv) ?? idx;
                var itemDisplay = $"{displayPath}[{label}]";
                DiffElements(bv, av, itemPath, itemDisplay, sensitive, results);
            }
            else if (i < afterLen)
            {
                var av = after[i];
                var label = TryGetItemLabel(av) ?? idx;
                var itemDisplay = $"{displayPath}[{label}]";
                results.Add(new ConfigDiffItem(itemPath, itemDisplay, ConfigDiffKind.Added, null, Summarize(av, sensitive)));
            }
            else
            {
                var bv = before[i];
                var label = TryGetItemLabel(bv) ?? idx;
                var itemDisplay = $"{displayPath}[{label}]";
                results.Add(new ConfigDiffItem(itemPath, itemDisplay, ConfigDiffKind.Removed, Summarize(bv, sensitive), null));
            }
        }
    }

    private static string? TryGetItemLabel(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var key in new[] { "name", "username", "address" })
        {
            if (element.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                var text = prop.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
        }
        return null;
    }

    private static bool ScalarEquals(JsonElement a, JsonElement b) => a.ValueKind switch
    {
        JsonValueKind.String => string.Equals(a.GetString(), b.GetString(), StringComparison.Ordinal),
        JsonValueKind.Number => string.Equals(a.GetRawText(), b.GetRawText(), StringComparison.Ordinal),
        JsonValueKind.True or JsonValueKind.False => a.GetBoolean() == b.GetBoolean(),
        JsonValueKind.Null or JsonValueKind.Undefined => true,
        _ => string.Equals(a.GetRawText(), b.GetRawText(), StringComparison.Ordinal),
    };

    private static string Summarize(JsonElement element, bool sensitive)
    {
        if (sensitive)
            return "••••••";

        var text = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? "",
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => "null",
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.Array => $"[{element.GetArrayLength()} items]",
            JsonValueKind.Object => SummarizeObject(element),
            _ => element.GetRawText(),
        };

        if (text.Length > MaxValueLength)
            return text[..(MaxValueLength - 1)] + "…";
        return text;
    }

    private static string SummarizeObject(JsonElement element)
    {
        var label = TryGetItemLabel(element);
        if (label is not null)
            return $"{{ {label} }}";
        var count = 0;
        foreach (var _ in element.EnumerateObject())
            count++;
        return $"{{ {count} fields }}";
    }
}
