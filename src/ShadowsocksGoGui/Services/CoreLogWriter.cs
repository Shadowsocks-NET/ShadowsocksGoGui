using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace ShadowsocksGoGui.Services;

/// <summary>Which core stream a line came from.</summary>
public enum CoreLogStream
{
    StdOut,
    StdErr,
}

/// <summary>
/// Appends the core's stdout/stderr to daily rolling files, mirroring the layout WinSW
/// produced for the same core: <c>ssgo_yyyyMMdd.out.log</c> and <c>ssgo_yyyyMMdd.err.log</c>.
/// Lines are queued and written by a timer so the process-output callbacks never block on
/// disk I/O, and the file is rotated as soon as a line belongs to a new day.
/// </summary>
public sealed class CoreLogWriter : IDisposable
{
    public const string FilePrefix = "ssgo_";
    private const int FlushThreshold = 256;
    private static readonly TimeSpan ErrorLogInterval = TimeSpan.FromMinutes(5);

    private readonly string _directory;
    private readonly int _retentionDays;
    private readonly Func<DateTime> _clock;
    private readonly object _gate = new();
    private readonly Queue<Entry> _pending = new();
    private readonly Timer _timer;

    private StreamWriter? _out;
    private StreamWriter? _err;
    private DateOnly _openDate;
    private bool _disposed;
    private DateTime _lastErrorLog = DateTime.MinValue;

    private readonly record struct Entry(DateTime Timestamp, CoreLogStream Stream, string Line);

    public CoreLogWriter(string directory, int retentionDays, Func<DateTime>? clock = null)
    {
        _directory = directory;
        _retentionDays = Math.Max(0, retentionDays);
        _clock = clock ?? (() => DateTime.Now);

        Directory.CreateDirectory(_directory);
        AppPaths.RestrictDirectory(_directory);
        DeleteExpired(DateOnly.FromDateTime(_clock()));
        _timer = new Timer(_ => Flush(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public string LogDirectory => _directory;

    public int RetentionDays => _retentionDays;

    public static string BuildFileName(DateTime timestamp, CoreLogStream stream)
    {
        var suffix = stream == CoreLogStream.StdErr ? ".err.log" : ".out.log";
        return FilePrefix + timestamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + suffix;
    }

    public static string BuildPath(string directory, DateTime timestamp, CoreLogStream stream) =>
        Path.Combine(directory, BuildFileName(timestamp, stream));

    public void Enqueue(CoreLogStream stream, string line)
    {
        if (string.IsNullOrEmpty(line))
            return;

        var flushNow = false;
        lock (_gate)
        {
            if (_disposed)
                return;
            _pending.Enqueue(new Entry(_clock(), stream, line));
            flushNow = _pending.Count >= FlushThreshold;
        }

        if (flushNow)
            Flush();
    }

    /// <summary>Writes everything queued so far and flushes the open files.</summary>
    public void Flush()
    {
        Entry[] batch;
        lock (_gate)
        {
            if (_disposed)
                return;
            if (_pending.Count == 0)
            {
                FlushWriters();
                return;
            }
            batch = _pending.ToArray();
            _pending.Clear();
        }

        try
        {
            foreach (var entry in batch)
                Write(entry);
            FlushWriters();
        }
        catch (Exception ex)
        {
            // A locked or full disk must not take the GUI down; the next flush retries.
            lock (_gate)
                CloseWriters();
            LogErrorOnce(ex);
        }
    }

    public void Dispose()
    {
        Entry[] batch;
        lock (_gate)
        {
            if (_disposed)
                return;
            batch = _pending.ToArray();
            _pending.Clear();
            _disposed = true;
        }

        try
        {
            foreach (var entry in batch)
                Write(entry);
        }
        catch (Exception ex)
        {
            LogErrorOnce(ex);
        }

        lock (_gate)
            CloseWriters();
        _timer.Dispose();
    }

    private void Write(in Entry entry)
    {
        var date = DateOnly.FromDateTime(entry.Timestamp);
        if (date != _openDate || _out is null || _err is null)
            Open(date);

        var writer = entry.Stream == CoreLogStream.StdErr ? _err : _out;
        writer!.WriteLine(entry.Line);
    }

    private void Open(DateOnly date)
    {
        CloseWriters();
        var timestamp = date.ToDateTime(TimeOnly.MinValue);
        _out = CreateWriter(BuildPath(_directory, timestamp, CoreLogStream.StdOut));
        _err = CreateWriter(BuildPath(_directory, timestamp, CoreLogStream.StdErr));
        _openDate = date;
        DeleteExpired(date);
    }

    private StreamWriter CreateWriter(string path)
    {
        var stream = new FileStream(
            path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
        return new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n" };
    }

    private void FlushWriters()
    {
        _out?.Flush();
        _err?.Flush();
    }

    private void CloseWriters()
    {
        try { _out?.Dispose(); } catch { }
        try { _err?.Dispose(); } catch { }
        _out = null;
        _err = null;
        _openDate = default;
    }

    /// <summary>Deletes day files older than the retention window; 0 keeps everything.</summary>
    private void DeleteExpired(DateOnly today)
    {
        if (_retentionDays <= 0)
            return;

        var cutoff = today.AddDays(-_retentionDays);
        try
        {
            foreach (var file in Directory.EnumerateFiles(_directory, FilePrefix + "*.log"))
            {
                if (!TryReadDate(Path.GetFileName(file), out var date) || date >= cutoff)
                    continue;
                try { File.Delete(file); } catch { }
            }
        }
        catch (Exception ex)
        {
            LogErrorOnce(ex);
        }
    }

    private static bool TryReadDate(string fileName, out DateOnly date)
    {
        date = default;
        if (!fileName.StartsWith(FilePrefix, StringComparison.Ordinal) || fileName.Length < FilePrefix.Length + 8)
            return false;
        var stamp = fileName.AsSpan(FilePrefix.Length, 8);
        return DateOnly.TryParseExact(
            stamp, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private void LogErrorOnce(Exception ex)
    {
        var now = DateTime.UtcNow;
        if (now - _lastErrorLog < ErrorLogInterval)
            return;
        _lastErrorLog = now;
        Diag.Exception("CoreLogWriter", ex);
    }
}