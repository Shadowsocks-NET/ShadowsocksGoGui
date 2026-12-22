using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ShadowsocksGoGui.Models;

namespace ShadowsocksGoGui.Services;

/// <summary>
/// Reads and writes shadowsocks-go JSON configuration files with zero reflection.
/// The writer streams directly to <see cref="Utf8JsonWriter"/> and mirrors Go's <c>omitzero</c>
/// behavior: untouched optional members are omitted, required members are always emitted,
/// and unknown members loaded from disk are preserved.
/// </summary>
public static class ConfigJson
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static ConfigFile Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return ParseUtf8(bytes);
    }

    public static ConfigFile Parse(string text)
    {
        using var _ = CfgObject.SuppressAnyChanged();
        var cfg = JsonSerializer.Deserialize(text, AppJsonContext.ConfigRead.ConfigFile);
        if (cfg is null)
            throw new InvalidDataException("Configuration is empty.");
        CfgMetadata.StripNullListItems(cfg);
        return cfg;
    }

    private static ConfigFile ParseUtf8(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
            utf8 = utf8.Slice(3);
        using var _ = CfgObject.SuppressAnyChanged();
        var cfg = JsonSerializer.Deserialize(utf8, AppJsonContext.ConfigRead.ConfigFile);
        if (cfg is null)
            throw new InvalidDataException("Configuration is empty.");
        CfgMetadata.StripNullListItems(cfg);
        return cfg;
    }

    public static string Serialize(ConfigFile config)
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            CfgMetadata.WriteObject(writer, config);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static void Save(string path, ConfigFile config)
    {
        // Stream UTF-8 directly without materializing an intermediate string copy.
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            CfgMetadata.WriteObject(writer, config);
        }
        var nl = buffer.GetSpan(1);
        nl[0] = (byte)'\n';
        buffer.Advance(1);

        // Never write the file in place: the editor autosaves every 700 ms, so a crash or a
        // full disk during a plain write would truncate a working profile.
        AtomicFile.WriteAllBytes(path, buffer.WrittenSpan);
        AppPaths.RestrictFile(path);
    }

    public static ConfigFile Clone(ConfigFile config)
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            CfgMetadata.WriteObject(writer, config);
        }
        return ParseUtf8(buffer.WrittenSpan);
    }
}
