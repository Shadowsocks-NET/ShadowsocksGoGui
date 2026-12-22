using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ShadowsocksGoGui.Services;

/// <summary>Minimal file logger used for startup diagnostics and crash reports.</summary>
public static class Diag
{
    private const long MaxLogBytes = 512 * 1024;
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
    private static readonly Lock Gate = new();
    private static string? _initializedPath;
    private static long _writtenBytes;

    public static string LogPath => AppPaths.GuiLogFile;

    private static void EnsureStarted(string path)
    {
        if (string.Equals(_initializedPath, path, StringComparison.Ordinal))
        {
            if (_writtenBytes >= MaxLogBytes)
                RotateIfOversized(path);
            return;
        }

        try
        {
            AppPaths.EnsureCreated();
            RotateIfOversized(path);
            _writtenBytes = File.Exists(path) ? new FileInfo(path).Length : 0;
            _initializedPath = path;
        }
        catch
        {
            // Logging must never break the app.
        }
    }

    private static void RotateIfOversized(string path)
    {
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
            {
                File.Move(path, path + ".old", overwrite: true);
                _writtenBytes = 0;
            }
        }
        catch
        {
        }
    }

    public static void Log(string message)
    {
        lock (Gate)
        {
            var path = LogPath;
            EnsureStarted(path);
            try
            {
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {message}{Environment.NewLine}";
                var created = _writtenBytes == 0 && !File.Exists(path);
                File.AppendAllText(path, line, Utf8NoBom);
                if (created)
                    AppPaths.RestrictFile(path);
                _writtenBytes += Utf8NoBom.GetByteCount(line);
            }
            catch
            {
            }
        }
    }

    public static void Exception(string where, Exception ex) =>
        Log($"{where}: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex}");
}

internal static class StartupDiagnostics
{
    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                Diag.Exception("UnhandledException", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Diag.Exception("UnobservedTaskException", e.Exception);
            e.SetObserved();
        };
        Diag.Log($"App starting (pid {Environment.ProcessId}, {Environment.OSVersion.VersionString})");
    }
}
