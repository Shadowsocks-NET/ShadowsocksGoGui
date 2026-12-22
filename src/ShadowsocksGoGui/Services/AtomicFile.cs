using System;
using System.Buffers;
using System.Diagnostics;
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
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    // Settings, profiles, rule sets and subscriptions can be saved from different threads
    // (autosave timer, shutdown flush, background downloads). Serialize replacements so a
    // save cannot race another save of the same path or overwrite its backup.
    private static readonly Lock Gate = new();

    /// <summary>Writes UTF-8 (no BOM) text to a temporary file and swaps it in atomically.</summary>
    public static void WriteAllText(string path, string text, bool keepBackup = true)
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
                WriteTempDurable(temp, text);
                ReplaceCore(temp, full, keepBackup ? full + ".bak" : null);
            }
            finally
            {
                TryDelete(temp);
            }
        }
    }

    /// <summary>Writes raw bytes to a temporary file and swaps it in atomically.</summary>
    public static void WriteAllBytes(string path, ReadOnlySpan<byte> data, bool keepBackup = true)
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
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = 64 * 1024,
                };
                if (!OperatingSystem.IsWindows())
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

                using (var stream = new FileStream(temp, options))
                {
                    stream.Write(data);
                    stream.Flush(flushToDisk: true);
                }
                ReplaceCore(temp, full, keepBackup ? full + ".bak" : null);
            }
            finally
            {
                TryDelete(temp);
            }
        }
    }

    private static void WriteTempDurable(string tempPath, string text)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = 16 * 1024,
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        using var stream = new FileStream(tempPath, options);
        using (var writer = new StreamWriter(stream, Utf8NoBom, 16 * 1024, leaveOpen: true))
        {
            writer.Write(text);
            writer.Flush();
        }
        stream.Flush(flushToDisk: true);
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
        {
            File.Replace(source, destination, backup, ignoreMetadataErrors: true);
            return;
        }
        try
        {
            File.Move(source, destination);
        }
        catch (IOException) when (File.Exists(destination))
        {
            File.Replace(source, destination, backup, ignoreMetadataErrors: true);
        }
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
    public static Task<long> CopyAsync(Stream source, Stream destination, long maxBytes, CancellationToken ct = default) =>
        CopyAsync(source, destination, maxBytes, totalBytes: 0, progress: null, ct);

    /// <summary>Copies a stream while enforcing a hard byte limit and optionally reporting progress.</summary>
    public static async Task<long> CopyAsync(Stream source, Stream destination, long maxBytes,
        long totalBytes, IProgress<(long Received, long Total)>? progress, CancellationToken ct = default)
    {
        var (written, _) = await CopyCoreAsync(source, destination, maxBytes, totalBytes, progress, hash: null, ct)
            .ConfigureAwait(false);
        return written;
    }

    /// <summary>
    /// Copies a stream while computing its lowercase hex SHA-256 digest in a single pass,
    /// avoiding a second disk read after download completes.
    /// </summary>
    public static async Task<(long Bytes, string Sha256Hex)> CopyAndHashSha256Async(
        Stream source, Stream destination, long maxBytes, long totalBytes,
        IProgress<(long Received, long Total)>? progress, CancellationToken ct = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var (written, digest) = await CopyCoreAsync(source, destination, maxBytes, totalBytes, progress, hash, ct)
            .ConfigureAwait(false);
        return (written, digest!);
    }

    private static async Task<(long Bytes, string? Sha256Hex)> CopyCoreAsync(
        Stream source, Stream destination, long maxBytes, long totalBytes,
        IProgress<(long Received, long Total)>? progress, IncrementalHash? hash, CancellationToken ct)
    {
        const int chunkSize = 81920;
        var buffer = ArrayPool<byte>.Shared.Rent(chunkSize);
        try
        {
            long total = 0;
            long lastReportedBytes = 0;
            var lastReportedAt = Stopwatch.GetTimestamp();
            while (true)
            {
                var read = await source.ReadAsync(buffer.AsMemory(0, chunkSize), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    if (progress is not null && total != lastReportedBytes)
                        progress.Report((total, totalBytes));
                    if (hash is null)
                        return (total, null);
                    Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
                    hash.GetHashAndReset(digest);
                    return (total, Convert.ToHexStringLower(digest));
                }

                total += read;
                if (total > maxBytes)
                    throw new InvalidDataException(
                        $"Data exceeded the {FormatByteLimit(maxBytes)} limit and was rejected.");

                hash?.AppendData(buffer.AsSpan(0, read));
                await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                if (progress is not null)
                {
                    var now = Stopwatch.GetTimestamp();
                    if (lastReportedBytes == 0 ||
                        total - lastReportedBytes >= 64 * 1024 ||
                        Stopwatch.GetElapsedTime(lastReportedAt, now) >= TimeSpan.FromMilliseconds(100))
                    {
                        lastReportedBytes = total;
                        lastReportedAt = now;
                        progress.Report((total, totalBytes));
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static string FormatByteLimit(long bytes)
    {
        if (bytes >= 1024L * 1024)
            return $"{bytes / (1024.0 * 1024):0.##} MB";
        if (bytes >= 1024)
            return $"{bytes / 1024.0:0.##} KB";
        return $"{bytes} B";
    }

    /// <summary>Computes the lowercase hex SHA-256 digest of a file.</summary>
    public static async Task<string> ComputeSha256Async(string path, CancellationToken ct = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>Compares a computed lowercase hex SHA-256 digest with an expected hex string or <c>sha256:</c>-prefixed digest.</summary>
    public static bool MatchesSha256(string actualHex, string? digestOrHex)
    {
        if (string.IsNullOrWhiteSpace(digestOrHex))
            return false;
        var expected = digestOrHex.AsSpan().Trim();
        if (expected.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            expected = expected.Slice("sha256:".Length);
        return expected.Length == 64 && actualHex.AsSpan().Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static void DeleteTemps(string full)
    {
        var dir = Path.GetDirectoryName(full);
        var fileName = Path.GetFileName(full);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return;

        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var name = Path.GetFileName(file.AsSpan());
                if (name.Length > fileName.Length + 5 &&
                    name.StartsWith(fileName, comparison) &&
                    name[fileName.Length] == '.' &&
                    name.EndsWith(".tmp", comparison))
                {
                    TryDelete(file);
                }
            }
        }
        catch
        {
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}

/// <summary>
/// Forward-only stream wrapper that enforces a hard upper bound on bytes read from an
/// untrusted decompression stream so archives can be parsed in a single pass without
/// materializing an intermediate uncompressed file on disk.
/// </summary>
internal sealed class BoundedReadStream(Stream inner, long maxBytes, bool leaveOpen = false) : Stream
{
    private long _totalRead;

    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => _totalRead;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var read = inner.Read(buffer);
        Account(read);
        return read;
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        await ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        Account(read);
        return read;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !leaveOpen)
            inner.Dispose();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!leaveOpen)
            await inner.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private void Account(int read)
    {
        if (read <= 0)
            return;
        _totalRead += read;
        if (_totalRead > maxBytes)
            throw new InvalidDataException(
                $"Data exceeded the {AtomicFile.FormatByteLimit(maxBytes)} limit and was rejected.");
    }
}
