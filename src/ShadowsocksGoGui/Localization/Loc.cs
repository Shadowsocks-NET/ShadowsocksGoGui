using System;
using System.Collections.Generic;
using System.Globalization;

namespace ShadowsocksGoGui.Localization;

public sealed record Tr(string Zh, string En);

/// <summary>
/// Very small localization layer. Every user-visible string is authored in Simplified Chinese and English
/// during development and compiled into the application (no runtime translation dependency).
/// </summary>
public static class Loc
{
    public const string ZhHans = "zh-Hans";
    public const string English = "en";

    private static readonly Dictionary<string, Tr> Map = new(StringComparer.Ordinal);
    private static string _language = ZhHans;

    static Loc()
    {
        foreach (var (k, v) in Strings.Ui) Map[k] = v;
        foreach (var (k, v) in Strings.Fields) Map[k] = v;
        foreach (var (k, v) in Strings.Help) Map[k] = v;
    }

    public static event EventHandler? Changed;

    public static string Language => _language;

    public static bool IsChinese => _language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<string> Languages { get; } = new[] { ZhHans, English };

    public static void SetLanguage(string language)
    {
        if (language is not (ZhHans or English))
            language = English;
        if (_language == language)
            return;
        _language = language;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static string T(string key)
    {
        if (Map.TryGetValue(key, out var tr))
            return IsChinese ? tr.Zh : tr.En;
        return key;
    }

    public static string F(string key, params object?[] args)
    {
        var format = T(key);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, format, args);
        }
        catch
        {
            return format;
        }
    }

    public static string LanguageName(string language) => language switch
    {
        ZhHans => "简体中文",
        English => "English",
        _ => language,
    };

    public static string Label(string property)
    {
        if (property.StartsWith("invert", StringComparison.Ordinal) && property.Length > 6)
            return T("l.invertPrefix") + Label(char.ToLowerInvariant(property[6]) + property[7..]);
        if (Map.TryGetValue("l." + property, out var tr))
            return IsChinese ? tr.Zh : tr.En;
        return Humanize(property);
    }

    public static string Help(string typeKey, string property)
    {
        if (Map.TryGetValue($"h.{typeKey}.{property}", out var tr) ||
            Map.TryGetValue($"h.shared.{property}", out tr) ||
            Map.TryGetValue($"h.{property}", out tr))
        {
            return IsChinese ? tr.Zh : tr.En;
        }
        return "";
    }

    public static string Choice(string scope, string? value)
    {
        if (string.IsNullOrEmpty(value))
            return T("ui.defaultOption");
        if (Map.TryGetValue($"choice.{scope}.{value}", out var tr) ||
            Map.TryGetValue($"choice.{value}", out tr))
        {
            return IsChinese ? tr.Zh : tr.En;
        }
        return value;
    }

    public static string Kind(string kind) => kind switch
    {
        "domain" => T("ui.kindDomain"),
        "prefix" => T("ui.kindPrefix"),
        _ => kind,
    };

    private static string Humanize(string name)
    {
        var sb = new System.Text.StringBuilder(name.Length + 8);
        foreach (var c in name)
        {
            if (char.IsUpper(c) && sb.Length > 0)
                sb.Append(' ');
            sb.Append(c);
        }
        var s = sb.ToString();
        return s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;
    }
}
