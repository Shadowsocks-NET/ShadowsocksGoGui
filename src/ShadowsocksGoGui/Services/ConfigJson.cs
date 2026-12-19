using System;
using System.Collections;
using System.Collections.Concurrent;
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
    private readonly record struct PropMeta(PropertyInfo Property, string JsonName, bool Required, bool IsIntOrString);

    private static readonly ConcurrentDictionary<Type, PropMeta[]> PropCache = new();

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
        using var _ = CfgObject.SuppressAnyChanged();
        var cfg = JsonSerializer.Deserialize<ConfigFile>(text, ReadOptions);
        if (cfg is null)
            throw new InvalidDataException("Configuration is empty.");
        StripNullListItems(cfg);
        return cfg;
    }

    public static string Serialize(ConfigFile config) => ToNode(config)?.ToJsonString(WriteOptions) ?? "{}";

    public static void Save(string path, ConfigFile config)
    {
        // Never write the file in place: the editor autosaves every 700 ms, so a crash or a
        // full disk during a plain WriteAllText would truncate a working profile.
        AtomicFile.WriteAllText(path, Serialize(config) + "\n");
        AppPaths.RestrictFile(path);
    }

    public static ConfigFile Clone(ConfigFile config) => Parse(Serialize(config));

    private static PropMeta[] GetProps(Type type) =>
        PropCache.GetOrAdd(type, static t =>
        {
            var props = t.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            var list = new List<PropMeta>(props.Length);
            foreach (var prop in props)
            {
                if (prop.GetCustomAttribute<JsonExtensionDataAttribute>() is not null)
                    continue;
                var name = prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name;
                if (name is null)
                    continue;
                var required = prop.GetCustomAttribute<CfgRequiredAttribute>() is not null;
                var isIntOrString = name is "owner" or "group";
                list.Add(new PropMeta(prop, name, required, isIntOrString));
            }
            return list.ToArray();
        });

    private static void StripNullListItems(object? node)
    {
        if (node is null)
            return;

        if (node is IList list)
        {
            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] is null)
                    list.RemoveAt(i);
                else
                    StripNullListItems(list[i]);
            }
            return;
        }

        if (node is CfgObject)
        {
            foreach (var meta in GetProps(node.GetType()))
            {
                var pt = meta.Property.PropertyType;
                if (pt.IsValueType || pt == typeof(string) || pt == typeof(JsonElement))
                    continue;
                StripNullListItems(meta.Property.GetValue(node));
            }
        }
    }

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
            case byte v:
                return JsonValue.Create(v);
            case sbyte v:
                return JsonValue.Create(v);
            case short v:
                return JsonValue.Create(v);
            case ushort v:
                return JsonValue.Create(v);
            case int v:
                return JsonValue.Create(v);
            case uint v:
                return JsonValue.Create(v);
            case long v:
                return JsonValue.Create(v);
            case ulong v:
                return JsonValue.Create(v);
            case float v:
                return JsonValue.Create(v);
            case double v:
                return JsonValue.Create(v);
            case decimal v:
                return JsonValue.Create(v);
            case Enum e:
                return JsonValue.Create(e.ToString());
            case JsonNode n:
                return n.DeepClone();
            case IDictionary<string, JsonElement>:
                return null; // handled by the owning object
        }

        if (value is IEnumerable enumerable)
        {
            var arr = new JsonArray();
            foreach (var item in enumerable)
                arr.Add(ToNode(item));
            return arr;
        }

        return SerializeObject(value, skipIfZero: false);
    }

    private static JsonObject? SerializeObject(object value, bool skipIfZero)
    {
        if (skipIfZero && IsEffectivelyZeroSelection(value))
            return null;

        var obj = new JsonObject();
        var hasNonZero = false;

        foreach (var meta in GetProps(value.GetType()))
        {
            var v = meta.Property.GetValue(value);
            if (!meta.Required)
            {
                if (v is CfgObject childCfg)
                {
                    var childNode = SerializeObject(childCfg, skipIfZero: true);
                    if (childNode is null)
                        continue;
                    obj[meta.JsonName] = childNode;
                    hasNonZero = true;
                    continue;
                }
                if (IsZero(v))
                    continue;
            }

            if (!IsZero(v))
                hasNonZero = true;

            // jsoncfg.IntOrString: emit a JSON number when the text is an integer.
            if (meta.IsIntOrString && v is string os && os.Length > 0 && IsAsciiDigits(os))
            {
                if (long.TryParse(os, NumberStyles.None, CultureInfo.InvariantCulture, out var lv))
                {
                    obj[meta.JsonName] = JsonValue.Create(lv);
                    continue;
                }
            }

            obj[meta.JsonName] = ToNode(v);
        }

        if (value is CfgObject cfg && cfg.Extra is { Count: > 0 })
        {
            hasNonZero = true;
            foreach (var kv in cfg.Extra)
                obj[kv.Key] = JsonNode.Parse(kv.Value.GetRawText());
        }

        return skipIfZero && !hasNonZero ? null : obj;
    }

    /// <summary>
    /// TcpClientSelection/UdpClientSelection default Policy to "round-robin" for UI convenience;
    /// treat them as empty (omitzero) when no clients, probe settings, or unknown fields are set.
    /// </summary>
    private static bool IsEffectivelyZeroSelection(object value) => value switch
    {
        TcpClientSelection tcp => tcp.Clients.Count == 0 && tcp.Extra is not { Count: > 0 } && IsZero(tcp.Probe),
        UdpClientSelection udp => udp.Clients.Count == 0 && udp.Extra is not { Count: > 0 } && IsZero(udp.Probe),
        _ => false,
    };

    private static bool IsAsciiDigits(string text)
    {
        foreach (var c in text)
        {
            if (!char.IsAsciiDigit(c))
                return false;
        }
        return true;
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
            case ICollection c:
                return c.Count == 0;
            case IEnumerable e:
            {
                var enumerator = e.GetEnumerator();
                try { return !enumerator.MoveNext(); }
                finally { (enumerator as IDisposable)?.Dispose(); }
            }
            case CfgObject cfg:
                if (cfg.Extra is { Count: > 0 })
                    return false;
                if (IsEffectivelyZeroSelection(cfg))
                    return true;
                foreach (var meta in GetProps(cfg.GetType()))
                {
                    if (!IsZero(meta.Property.GetValue(cfg)))
                        return false;
                }
                return true;
            default:
                return false;
        }
    }
}
