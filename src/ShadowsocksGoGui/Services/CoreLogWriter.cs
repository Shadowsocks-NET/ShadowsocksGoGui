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
    private const int MaxPendingLines = 16384;
    private static readonly TimeSpan FlushDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ErrorLogInterval = TimeSpan.FromMinutes(5);
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    private readonly string _directory;
    private readonly int _retentionDays;
    private readonly Func<DateTime> _clock;
    private readonly Lock _gate = new();
    private readonly Lock _ioGate = new();
    private readonly Queue<Entry> _pending = new();
    private readonly List<Entry> _flushBuffer = new(FlushThreshold);
    private readonly Timer _timer;

    private StreamWriter? _out;
    private StreamWriter? _err;
    private DateOnly _openDate;
    private bool _timerArmed;
    private bool _disposed;
    private DateTime _lastErrorLog = DateTime.MinValue;

    private readonly record struct Entry(DateTime Timestamp, CoreLogStream Stream, string Line);

    public CoreLogWriter(string directory, int retentionDays, Func<DateTime>? clock = null)
    {
        _directory = directory;
        _retentionDays = Math.Max(0, retentionDays);
        _clock = clock ?? (static () => DateTime.Now);

        Directory.CreateDirectory(_directory);
        AppPaths.RestrictDirectory(_directory);
        DeleteExpired(DateOnly.FromDateTime(_clock()));
        _timer = new Timer(static state => ((CoreLogWriter)state!).Flush(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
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

        var triggerImmediate = false;
        var armTimer = false;
        lock (_gate)
        {
            if (_disposed)
                return;
            while (_pending.Count >= MaxPendingLines)
                _pending.Dequeue();
            _pending.Enqueue(new Entry(_clock(), stream, line));
            if (_pending.Count >= FlushThreshold)
            {
                _timerArmed = true;
                triggerImmediate = true;
            }
            else if (!_timerArmed)
            {
                _timerArmed = true;
                armTimer = true;
            }
        }

        if (triggerImmediate)
        {
            try { _timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
        }
        else if (armTimer)
        {
            try { _timer.Change(FlushDelay, Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>Writes everything queued so far and flushes the open files.</summary>
    public void Flush()
    {
        lock (_ioGate)
        {
            _flushBuffer.Clear();
            lock (_gate)
            {
                _timerArmed = false;
                if (_disposed)
                    return;
                if (_pending.Count == 0)
                {
                    try { FlushWriters(); } catch (Exception ex) { CloseWriters(); LogErrorOnce(ex); }
                    return;
                }
                while (_pending.TryDequeue(out var entry))
                    _flushBuffer.Add(entry);
            }

            try
            {
                foreach (var entry in _flushBuffer)
                    Write(entry);
                FlushWriters();
            }
            catch (Exception ex)
            {
                CloseWriters();
                LogErrorOnce(ex);
            }
            finally
            {
                _flushBuffer.Clear();
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _timerArmed = false;
        }

        try { _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
        _timer.Dispose();

        lock (_ioGate)
        {
            _flushBuffer.Clear();
            lock (_gate)
            {
                while (_pending.TryDequeue(out var entry))
                    _flushBuffer.Add(entry);
            }

            try
            {
                foreach (var entry in _flushBuffer)
                    Write(entry);
                FlushWriters();
            }
            catch (Exception ex)
            {
                LogErrorOnce(ex);
            }
            finally
            {
                _flushBuffer.Clear();
                CloseWriters();
            }
        }
    }

    private void Write(in Entry entry)
    {
        var date = DateOnly.FromDateTime(entry.Timestamp);
        if (date != _openDate)
        {
            CloseWriters();
            _openDate = date;
            DeleteExpired(date);
        }

        var writer = GetOrCreateWriter(date, entry.Stream);
        writer.WriteLine(entry.Line);
    }

    private StreamWriter GetOrCreateWriter(DateOnly date, CoreLogStream stream)
    {
        if (stream == CoreLogStream.StdErr)
            return _err ??= CreateWriter(BuildPath(_directory, date.ToDateTime(TimeOnly.MinValue), CoreLogStream.StdErr));
        return _out ??= CreateWriter(BuildPath(_directory, date.ToDateTime(TimeOnly.MinValue), CoreLogStream.StdOut));
    }

    private static StreamWriter CreateWriter(string path)
    {
        var created = !File.Exists(path);
        var options = new FileStreamOptions
        {
            Mode = FileMode.Append,
            Access = FileAccess.Write,
            Share = FileShare.ReadWrite | FileShare.Delete,
            BufferSize = 64 * 1024,
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        var stream = new FileStream(path, options);
        if (created)
            AppPaths.RestrictFile(path);
        return new StreamWriter(stream, Utf8NoBom) { NewLine = "\n" };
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

    private void DeleteExpired(DateOnly today)
    {
        if (_retentionDays <= 0 || !Directory.Exists(_directory))
            return;

        var cutoff = today.AddDays(-_retentionDays);
        try
        {
            foreach (var file in Directory.EnumerateFiles(_directory, FilePrefix + "*.log"))
            {
                if (!TryReadDate(Path.GetFileName(file.AsSpan()), out var date) || date >= cutoff)
                    continue;
                try { File.Delete(file); } catch { }
            }
        }
        catch (Exception ex)
        {
            LogErrorOnce(ex);
        }
    }

    private static bool TryReadDate(ReadOnlySpan<char> fileName, out DateOnly date)
    {
        date = default;
        if (!fileName.StartsWith(FilePrefix, StringComparison.Ordinal) || fileName.Length < FilePrefix.Length + 8)
            return false;
        var stamp = fileName.Slice(FilePrefix.Length, 8);
        return DateOnly.TryParseExact(stamp, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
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
