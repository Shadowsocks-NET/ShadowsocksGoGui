using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;

namespace ShadowsocksGoGui.Services;

/// <summary>Global application preferences (not part of any shadowsocks-go profile).</summary>
public sealed class AppSettings : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value))
            return false;
        storage = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }
    public string CorePath { get => field; set { if (SetProperty(ref field, value ?? "")) AppSettingsStore.RequestSave(); } } = "";
    public bool AutoCheckCoreUpdates { get => field; set { if (SetProperty(ref field, value)) AppSettingsStore.RequestSave(); } }
    public bool AutoDownloadCoreUpdates { get => field; set { if (SetProperty(ref field, value)) AppSettingsStore.RequestSave(); } }
    public string UpdateChannel { get => field; set { if (SetProperty(ref field, value == "beta" ? "beta" : "stable")) AppSettingsStore.RequestSave(); } } = "stable";
    public string Language { get => field; set { if (SetProperty(ref field, value ?? "")) AppSettingsStore.RequestSave(); } } = "";
    public string Theme { get => field; set { if (SetProperty(ref field, value ?? "system")) AppSettingsStore.RequestSave(); } } = "system";
    public string SeasonalEasterEgg { get => field; set { if (SetProperty(ref field, value ?? "auto")) AppSettingsStore.RequestSave(); } } = "auto";
    public string LogLevel { get => field; set { if (SetProperty(ref field, value ?? "warn")) AppSettingsStore.RequestSave(); } } = "warn";
    public int StatsRefreshSeconds { get => field; set { if (SetProperty(ref field, Math.Clamp(value, 1, 300))) AppSettingsStore.RequestSave(); } } = 5;
    public bool ShowInlineHelp { get => field; set { if (SetProperty(ref field, value)) AppSettingsStore.RequestSave(); } } = true;
    public string LastProfile { get => field; set { if (SetProperty(ref field, value ?? "")) AppSettingsStore.RequestSave(); } } = "";
    public bool ConfirmDestructiveActions { get => field; set { if (SetProperty(ref field, value)) AppSettingsStore.RequestSave(); } } = true;
    public bool CheckSubscriptionUpdatesOnStartup { get => field; set { if (SetProperty(ref field, value)) AppSettingsStore.RequestSave(); } }
    public bool EnableTrayIcon { get => field; set { if (SetProperty(ref field, value)) AppSettingsStore.RequestSave(); } } = OperatingSystem.IsWindows();
    public bool CloseToTray { get => field; set { if (SetProperty(ref field, value)) AppSettingsStore.RequestSave(); } } = OperatingSystem.IsWindows();
    public bool StartMinimized { get => field; set { if (SetProperty(ref field, value)) AppSettingsStore.RequestSave(); } }
    public bool AutoStartAtLogin { get => field; set { if (SetProperty(ref field, value)) AppSettingsStore.RequestSave(); } }
    public bool AutoConnectOnStartup { get => field; set { if (SetProperty(ref field, value)) AppSettingsStore.RequestSave(); } }
    public bool SyncSystemProxy { get => field; set { if (SetProperty(ref field, value)) AppSettingsStore.RequestSave(); } } = OperatingSystem.IsWindows();
    public string SystemProxyBypass { get => field; set { if (SetProperty(ref field, value ?? "")) AppSettingsStore.RequestSave(); } } = "";
    public bool AutoRestartCoreOnCrash { get => field; set { if (SetProperty(ref field, value)) AppSettingsStore.RequestSave(); } } = true;
    public string StartupProfileMode { get => field; set { if (SetProperty(ref field, value ?? "last")) AppSettingsStore.RequestSave(); } } = "last";
    public string StartupProfile { get => field; set { if (SetProperty(ref field, value ?? "")) AppSettingsStore.RequestSave(); } } = "";

    /// <summary>Keeps the core's own stdout/stderr in daily files, like the WinSW service did.</summary>
    public bool CoreLogToFile { get => field; set { if (SetProperty(ref field, value)) AppSettingsStore.RequestSave(); } } = true;

    /// <summary>Days of core log files to keep; 0 keeps every file.</summary>
    public int CoreLogRetentionDays { get => field; set { if (SetProperty(ref field, Math.Clamp(value, 0, 3650))) AppSettingsStore.RequestSave(); } } = 30;
}

public static class AppSettingsStore
{
    private static readonly Lock Gate = new();
    private static readonly Lock IoGate = new();
    private static AppSettings? _current;
    private static string? _pending;
    private static Timer? _timer;
    private static int _suppressSaveDepth;

    public static AppSettings Load()
    {
        AppPaths.EnsureCreated();
        AppSettings? loaded = null;
        var fileExisted = File.Exists(AppPaths.SettingsFile);

        Interlocked.Increment(ref _suppressSaveDepth);
        try
        {
            if (fileExisted)
                loaded = TryRead(AppPaths.SettingsFile);
            if (loaded is null)
            {
                var backupPath = AppPaths.SettingsFile + ".bak";
                if (File.Exists(backupPath))
                    loaded = TryRead(backupPath);
            }

            _current = loaded ?? new AppSettings();
            if (string.IsNullOrEmpty(_current.Language))
                _current.Language = DetectDefaultLanguage();
        }
        finally
        {
            Interlocked.Decrement(ref _suppressSaveDepth);
        }

        // Only auto-save initial defaults when no settings file existed yet.
        // If an existing file was unreadable/locked, do not overwrite it with defaults.
        if (!fileExisted && loaded is null)
            RequestSave();
        return _current;
    }

    private static AppSettings? TryRead(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            ReadOnlySpan<byte> span = bytes;
            if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
                span = span.Slice(3);
            return JsonSerializer.Deserialize(span, AppJsonContext.Indented.AppSettings);
        }
        catch (Exception ex)
        {
            Diag.Exception($"AppSettingsStore.TryRead({Path.GetFileName(path)})", ex);
            return null;
        }
    }

    private static string DetectDefaultLanguage()
    {
        var culture = CultureInfo.CurrentUICulture;
        return culture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase)
            ? "zh-Hans"
            : "en";
    }

    /// <summary>
    /// Coalesces the many property changes produced while editing settings into a single write.
    /// The snapshot is serialized on the calling (UI) thread so the timer thread only sees text.
    /// </summary>
    public static void RequestSave()
    {
        if (Volatile.Read(ref _suppressSaveDepth) > 0)
            return;

        var current = _current;
        if (current is null)
            return;

        string json;
        try
        {
            json = JsonSerializer.Serialize(current, AppJsonContext.Indented.AppSettings);
        }
        catch (Exception ex)
        {
            Diag.Exception("AppSettingsStore.Serialize", ex);
            return;
        }

        lock (Gate)
        {
            _pending = json;
            _timer ??= new Timer(static _ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
            _timer.Change(600, Timeout.Infinite);
        }
    }

    /// <summary>Writes any pending change immediately. Called from the shutdown path.</summary>
    public static void Flush()
    {
        lock (IoGate)
        {
            string? json;
            lock (Gate)
            {
                json = _pending;
                _pending = null;
                _timer?.Change(Timeout.Infinite, Timeout.Infinite);
            }

            if (json is null)
                return;

            try
            {
                AppPaths.EnsureCreated();
                AtomicFile.WriteAllText(AppPaths.SettingsFile, json);
                AppPaths.RestrictFile(AppPaths.SettingsFile);
            }
            catch (Exception ex)
            {
                Diag.Exception("AppSettingsStore.Flush", ex);
            }
        }
    }
}
