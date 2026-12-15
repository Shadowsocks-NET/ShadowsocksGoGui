using System;
using System.IO;
using System.Security.Cryptography;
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
    // Settings, profiles, rule sets and subscriptions can be saved from different threads
    // (autosave timer, shutdown flush, background downloads). Serialize replacements so a
    // save cannot race another save of the same path or overwrite its backup.
    private static readonly object Gate = new();

    /// <summary>Writes UTF-8 (no BOM) text to a temporary file and swaps it in atomically.</summary>
    public static void WriteAllText(string path, string text)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        lock (Gate)
        {
            try
            {
                File.WriteAllText(temp, text, new UTF8Encoding(false));
                ReplaceCore(temp, full, full + ".bak");
            }
            finally
            {
                TryDelete(temp);
            }
        }
    }

    /// <summary>
    /// Replaces <paramref name="destination"/> with <paramref name="source"/>. Both must live on the
    /// same volume, which is always the case for the files the GUI writes itself.
    /// </summary>
    public static void Replace(string source, string destination, string? backup = null)
    {
        lock (Gate)
            ReplaceCore(source, destination, backup);
    }

    private static void ReplaceCore(string source, string destination, string? backup)
    {
        if (File.Exists(destination))
            File.Replace(source, destination, backup, ignoreMetadataErrors: true);
        else
            File.Move(source, destination);
    }

    /// <summary>
    /// Deletes a file together with its backup and any temporary siblings.
    /// Returns false when the main file could not be removed, e.g. because it is locked.
    /// </summary>
    public static bool Delete(string path)
    {
        var full = Path.GetFullPath(path);
        lock (Gate)
        {
            try
            {
                File.Delete(full);
            }
            catch (Exception ex)
            {
                Diag.Exception("AtomicFile.Delete", ex);
                return false;
            }

            TryDelete(full + ".bak");
            DeleteTemps(full);
            return true;
        }
    }

    /// <summary>Deletes only the backup/temporary siblings, keeping the current file.</summary>
    public static void DeleteBackup(string path)
    {
        var full = Path.GetFullPath(path);
        lock (Gate)
        {
            TryDelete(full + ".bak");
            DeleteTemps(full);
        }
    }

    /// <summary>Copies a stream while enforcing a hard byte limit (guards against decompression bombs).</summary>
    public static Task<long> CopyAsync(Stream source, Stream destination, long maxBytes,
        CancellationToken ct = default) =>
        CopyAsync(source, destination, maxBytes, totalBytes: 0, progress: null, ct);

    /// <summary>Copies a stream while enforcing a hard byte limit and optionally reporting progress.</summary>
    public static async Task<long> CopyAsync(Stream source, Stream destination, long maxBytes,
        long totalBytes, IProgress<(long Received, long Total)>? progress, CancellationToken ct = default)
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
            progress?.Report((total, totalBytes));
        }
    }

    /// <summary>Computes the lowercase hex SHA-256 digest of a file.</summary>
    public static async Task<string> ComputeSha256Async(string path, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Compares a computed lowercase hex SHA-256 digest with an expected hex string or <c>sha256:</c>-prefixed digest.</summary>
    public static bool MatchesSha256(string actualHex, string? digestOrHex)
    {
        if (string.IsNullOrWhiteSpace(digestOrHex))
            return false;
        var expected = digestOrHex.Trim();
        if (expected.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            expected = expected["sha256:".Length..];
        return expected.Length == 64 && string.Equals(actualHex, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static void DeleteTemps(string full)
    {
        var dir = Path.GetDirectoryName(full);
        var fileName = Path.GetFileName(full);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return;

        foreach (var file in Directory.EnumerateFiles(dir))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith(fileName + ".", StringComparison.Ordinal) &&
                name.EndsWith(".tmp", StringComparison.Ordinal))
                TryDelete(file);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
