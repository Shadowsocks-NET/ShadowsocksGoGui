using System;
using System.Diagnostics;
using System.IO;

namespace ShadowsocksGoGui.Services;

/// <summary>Minimal file logger used for startup diagnostics and crash reports.</summary>
public static class Diag
{
    private static readonly object Gate = new();
    private static bool _started;

    public static string LogPath => Path.Combine(AppPaths.DataRoot, "gui.log");

    private static void EnsureStarted()
    {
        if (_started)
            return;
        _started = true;
        try
        {
            AppPaths.EnsureCreated();
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 512 * 1024)
                File.Move(LogPath, LogPath + ".old", overwrite: true);
        }
        catch
        {
            // Logging must never break the app.
        }
    }

    public static void Log(string message)
    {
        lock (Gate)
        {
            EnsureStarted();
            try
            {
                File.AppendAllText(LogPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {message}{Environment.NewLine}");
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
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Diag.Exception("UnobservedTaskException", e.Exception);
            e.SetObserved();
        };
        Diag.Log($"App starting (pid {Process.GetCurrentProcess().Id}, {Environment.OSVersion.VersionString})");
    }
}
