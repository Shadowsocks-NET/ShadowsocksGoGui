using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ShadowsocksGoGui.Services;

/// <summary>
/// Durable file helpers. Everything the GUI persists goes through here so that an
/// interrupted write can never leave a half-written profile, rule set or settings file.
/// </summary>
internal static class AtomicFile
{
    /// <summary>Writes UTF-8 (no BOM) text to a temporary file and swaps it in atomically.</summary>
    public static void WriteAllText(string path, string text)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var temp = full + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        Replace(temp, full, full + ".bak");
    }

    /// <summary>
    /// Replaces <paramref name="destination"/> with <paramref name="source"/>. Both must live on the
    /// same volume, which is always the case for the files the GUI writes itself.
    /// </summary>
    public static void Replace(string source, string destination, string? backup = null)
    {
        if (File.Exists(destination))
            File.Replace(source, destination, backup, ignoreMetadataErrors: true);
        else
            File.Move(source, destination);
    }

    /// <summary>Copies a stream while enforcing a hard byte limit (guards against decompression bombs).</summary>
    public static async Task<long> CopyAsync(Stream source, Stream destination, long maxBytes,
        CancellationToken ct = default)
    {
        var buffer = new byte[81920];
        long total = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
                return total;

            total += read;
            if (total > maxBytes)
                throw new InvalidDataException(
                    $"Data exceeded the {maxBytes / (1024 * 1024)} MB limit and was rejected.");

            await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
    }
}
