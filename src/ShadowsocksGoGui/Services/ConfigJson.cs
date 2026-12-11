using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ShadowsocksGoGui.Models;

namespace ShadowsocksGoGui.Services;

/// <summary>
/// Reads and writes shadowsocks-go JSON configuration files.
/// The writer mirrors Go's <c>omitzero</c> behavior: untouched optional members are omitted,
/// required members are always emitted, and unknown members loaded from disk are preserved.
/// </summary>
public static class ConfigJson
{
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static ConfigFile Load(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        return Parse(text);
    }

    public static ConfigFile Parse(string text)
    {
        var cfg = JsonSerializer.Deserialize<ConfigFile>(text, ReadOptions);
        if (cfg is null)
            throw new InvalidDataException("Configuration is empty.");
        return cfg;
    }

    public static string Serialize(ConfigFile config) => ToNode(config)?.ToJsonString(WriteOptions) ?? "{}";

    public static void Save(string path, ConfigFile config)
    {
        // Never write the file in place: the editor autosaves every 700 ms, so a crash or a
        // full disk during a plain WriteAllText would truncate a working profile.
        AtomicFile.WriteAllText(path, Serialize(config) + "\n");
    }

    public static ConfigFile Clone(ConfigFile config) => Parse(Serialize(config));

    // -----------------------------------------------------------------------
    // Reflection -> JsonNode
    // -----------------------------------------------------------------------

    private static JsonNode? ToNode(object? value)
    {
        if (value is null)
            return null;

        switch (value)
        {
            case JsonElement je:
                return JsonNode.Parse(je.GetRawText());
            case string s:
                return JsonValue.Create(s);
            case bool b:
                return JsonValue.Create(b);
            case byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal:
                return JsonSerializer.SerializeToNode(value);
            case Enum e:
                return JsonValue.Create(e.ToString());
            case JsonNode n:
                return n.DeepClone();
            case IDictionary<string, JsonElement> extras:
                return null; // handled by the owning object
        }

        if (value is IEnumerable enumerable)
        {
            var arr = new JsonArray();
            foreach (var item in enumerable)
                arr.Add(ToNode(item));
            return arr;
        }

        var obj = new JsonObject();
        foreach (var prop in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetCustomAttribute<JsonExtensionDataAttribute>() is not null)
                continue;
            var name = prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name;
            if (name is null)
                continue;

            var v = prop.GetValue(value);
            var required = prop.GetCustomAttribute<CfgRequiredAttribute>() is not null;
            if (!required && IsZero(v))
                continue;

            // jsoncfg.IntOrString: emit a JSON number when the text is an integer.
            if ((name is "owner" or "group") && v is string os && os.Length > 0 && os.All(char.IsAsciiDigit))
            {
                if (long.TryParse(os, NumberStyles.None, CultureInfo.InvariantCulture, out var lv))
                {
                    obj[name] = JsonValue.Create(lv);
                    continue;
                }
            }

            obj[name] = ToNode(v);
        }

        if (value is CfgObject cfg && cfg.Extra is { Count: > 0 })
        {
            foreach (var kv in cfg.Extra)
                obj[kv.Key] = JsonNode.Parse(kv.Value.GetRawText());
        }

        return obj;
    }

    private static bool IsZero(object? value)
    {
        switch (value)
        {
            case null:
                return true;
            case string s:
                return s.Length == 0;
            case bool b:
                return !b;
            case byte b:
                return b == 0;
            case sbyte sb:
                return sb == 0;
            case short sh:
                return sh == 0;
            case ushort ush:
                return ush == 0;
            case int i:
                return i == 0;
            case uint ui:
                return ui == 0;
            case long l:
                return l == 0;
            case ulong ul:
                return ul == 0;
            case float f:
                return f == 0;
            case double d:
                return d == 0;
            case decimal m:
                return m == 0;
            case JsonElement je:
                return je.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;
            case IEnumerable e:
                return !e.Cast<object?>().Any();
            case CfgObject cfg:
                if (cfg.Extra is { Count: > 0 })
                    return false;
                foreach (var p in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (p.GetCustomAttribute<JsonExtensionDataAttribute>() is not null)
                        continue;
                    if (p.GetCustomAttribute<JsonPropertyNameAttribute>() is null)
                        continue;
                    if (!IsZero(p.GetValue(value)))
                        return false;
                }
                return true;
            default:
                return false;
        }
    }
}
