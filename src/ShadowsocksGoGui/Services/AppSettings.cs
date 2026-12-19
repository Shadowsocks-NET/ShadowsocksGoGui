using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ShadowsocksGoGui.Services;

/// <summary>Global application preferences (not part of any shadowsocks-go profile).</summary>
public sealed class AppSettings : ObservableObject
{
    private string _corePath = "";
    private bool _autoCheckCoreUpdates;
    private bool _autoDownloadCoreUpdates;
    private string _language = "";
    private string _theme = "system";
    private string _logLevel = "warn";
    private int _statsRefreshSeconds = 5;
    private bool _showInlineHelp = true;
    private string _lastProfile = "";
    private bool _confirmDestructiveActions = true;
    private bool _checkSubscriptionUpdatesOnStartup;
    private bool _enableTrayIcon = OperatingSystem.IsWindows();
    private bool _closeToTray = OperatingSystem.IsWindows();
    private bool _startMinimized;
    private bool _autoStartAtLogin;
    private bool _autoConnectOnStartup;
    private bool _syncSystemProxy = OperatingSystem.IsWindows();
    private string _systemProxyBypass = "";
    private bool _autoRestartCoreOnCrash = true;
    private string _startupProfileMode = "last";
    private string _startupProfile = "";
    private bool _coreLogToFile = true;
    private int _coreLogRetentionDays = 30;

    public string CorePath { get => _corePath; set { if (SetProperty(ref _corePath, value ?? "")) AppSettingsStore.RequestSave(); } }
    public bool AutoCheckCoreUpdates { get => _autoCheckCoreUpdates; set { if (SetProperty(ref _autoCheckCoreUpdates, value)) AppSettingsStore.RequestSave(); } }
    public bool AutoDownloadCoreUpdates { get => _autoDownloadCoreUpdates; set { if (SetProperty(ref _autoDownloadCoreUpdates, value)) AppSettingsStore.RequestSave(); } }
    public string Language { get => _language; set { if (SetProperty(ref _language, value ?? "")) AppSettingsStore.RequestSave(); } }
    public string Theme { get => _theme; set { if (SetProperty(ref _theme, value ?? "system")) AppSettingsStore.RequestSave(); } }
    public string LogLevel { get => _logLevel; set { if (SetProperty(ref _logLevel, value ?? "warn")) AppSettingsStore.RequestSave(); } }
    public int StatsRefreshSeconds { get => _statsRefreshSeconds; set { if (SetProperty(ref _statsRefreshSeconds, Math.Clamp(value, 1, 300))) AppSettingsStore.RequestSave(); } }
    public bool ShowInlineHelp { get => _showInlineHelp; set { if (SetProperty(ref _showInlineHelp, value)) AppSettingsStore.RequestSave(); } }
    public string LastProfile { get => _lastProfile; set { if (SetProperty(ref _lastProfile, value ?? "")) AppSettingsStore.RequestSave(); } }
    public bool ConfirmDestructiveActions { get => _confirmDestructiveActions; set { if (SetProperty(ref _confirmDestructiveActions, value)) AppSettingsStore.RequestSave(); } }
    public bool CheckSubscriptionUpdatesOnStartup { get => _checkSubscriptionUpdatesOnStartup; set { if (SetProperty(ref _checkSubscriptionUpdatesOnStartup, value)) AppSettingsStore.RequestSave(); } }
    public bool EnableTrayIcon { get => _enableTrayIcon; set { if (SetProperty(ref _enableTrayIcon, value)) AppSettingsStore.RequestSave(); } }
    public bool CloseToTray { get => _closeToTray; set { if (SetProperty(ref _closeToTray, value)) AppSettingsStore.RequestSave(); } }
    public bool StartMinimized { get => _startMinimized; set { if (SetProperty(ref _startMinimized, value)) AppSettingsStore.RequestSave(); } }
    public bool AutoStartAtLogin { get => _autoStartAtLogin; set { if (SetProperty(ref _autoStartAtLogin, value)) AppSettingsStore.RequestSave(); } }
    public bool AutoConnectOnStartup { get => _autoConnectOnStartup; set { if (SetProperty(ref _autoConnectOnStartup, value)) AppSettingsStore.RequestSave(); } }
    public bool SyncSystemProxy { get => _syncSystemProxy; set { if (SetProperty(ref _syncSystemProxy, value)) AppSettingsStore.RequestSave(); } }
    public string SystemProxyBypass { get => _systemProxyBypass; set { if (SetProperty(ref _systemProxyBypass, value ?? "")) AppSettingsStore.RequestSave(); } }
    public bool AutoRestartCoreOnCrash { get => _autoRestartCoreOnCrash; set { if (SetProperty(ref _autoRestartCoreOnCrash, value)) AppSettingsStore.RequestSave(); } }
    public string StartupProfileMode { get => _startupProfileMode; set { if (SetProperty(ref _startupProfileMode, value ?? "last")) AppSettingsStore.RequestSave(); } }
    public string StartupProfile { get => _startupProfile; set { if (SetProperty(ref _startupProfile, value ?? "")) AppSettingsStore.RequestSave(); } }

    /// <summary>Keeps the core's own stdout/stderr in daily files, like the WinSW service did.</summary>
    public bool CoreLogToFile { get => _coreLogToFile; set { if (SetProperty(ref _coreLogToFile, value)) AppSettingsStore.RequestSave(); } }

    /// <summary>Days of core log files to keep; 0 keeps every file.</summary>
    public int CoreLogRetentionDays
    {
        get => _coreLogRetentionDays;
        set { if (SetProperty(ref _coreLogRetentionDays, Math.Clamp(value, 0, 3650))) AppSettingsStore.RequestSave(); }
    }
}

public static class AppSettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static readonly object Gate = new();
    private static readonly object IoGate = new();
    private static AppSettings? _current;
    private static string? _pending;
    private static System.Threading.Timer? _timer;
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
            var text = File.ReadAllText(path);
            return JsonSerializer.Deserialize<AppSettings>(text, Options);
        }
        catch (Exception ex)
        {
            Diag.Exception($"AppSettingsStore.TryRead({Path.GetFileName(path)})", ex);
            return null;
        }
    }

    private static string DetectDefaultLanguage()
    {
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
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
            json = JsonSerializer.Serialize(current, Options);
        }
        catch (Exception ex)
        {
            Diag.Exception("AppSettingsStore.Serialize", ex);
            return;
        }

        lock (Gate)
        {
            _pending = json;
            _timer ??= new System.Threading.Timer(_ => Flush(), null,
                Timeout.Infinite, Timeout.Infinite);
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
