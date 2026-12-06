using System;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ShadowsocksGoGui.Services;

/// <summary>Global application preferences (not part of any shadowsocks-go profile).</summary>
public sealed class AppSettings : ObservableObject
{
    private string _corePath = "";
    private bool _autoCheckCoreUpdates = true;
    private bool _autoDownloadCoreUpdates;
    private string _language = "";
    private string _theme = "system";
    private string _logLevel = "info";
    private int _statsRefreshSeconds = 5;
    private bool _showInlineHelp = true;
    private string _lastProfile = "";
    private bool _confirmDestructiveActions = true;
    private bool _checkSubscriptionUpdatesOnStartup = true;
    private bool _enableTrayIcon = OperatingSystem.IsWindows();
    private bool _closeToTray = OperatingSystem.IsWindows();
    private bool _startMinimized;
    private bool _autoStartAtLogin;
    private bool _autoConnectOnStartup;
    private bool _syncSystemProxy = OperatingSystem.IsWindows();
    private string _startupProfileMode = "last";
    private string _startupProfile = "";

    public string CorePath { get => _corePath; set { if (SetProperty(ref _corePath, value ?? "")) AppSettingsStore.RequestSave(); } }
    public bool AutoCheckCoreUpdates { get => _autoCheckCoreUpdates; set { if (SetProperty(ref _autoCheckCoreUpdates, value)) AppSettingsStore.RequestSave(); } }
    public bool AutoDownloadCoreUpdates { get => _autoDownloadCoreUpdates; set { if (SetProperty(ref _autoDownloadCoreUpdates, value)) AppSettingsStore.RequestSave(); } }
    public string Language { get => _language; set { if (SetProperty(ref _language, value ?? "")) AppSettingsStore.RequestSave(); } }
    public string Theme { get => _theme; set { if (SetProperty(ref _theme, value ?? "system")) AppSettingsStore.RequestSave(); } }
    public string LogLevel { get => _logLevel; set { if (SetProperty(ref _logLevel, value ?? "info")) AppSettingsStore.RequestSave(); } }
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
    public string StartupProfileMode { get => _startupProfileMode; set { if (SetProperty(ref _startupProfileMode, value ?? "last")) AppSettingsStore.RequestSave(); } }
    public string StartupProfile { get => _startupProfile; set { if (SetProperty(ref _startupProfile, value ?? "")) AppSettingsStore.RequestSave(); } }
}

public static class AppSettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static AppSettings? _current;
    private static string? _pending;
    private static readonly object Gate = new();

    public static AppSettings Load()
    {
        AppPaths.EnsureCreated();
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var text = File.ReadAllText(AppPaths.SettingsFile);
                _current = JsonSerializer.Deserialize<AppSettings>(text, Options) ?? new AppSettings();
            }
            else
            {
                _current = new AppSettings();
            }
        }
        catch
        {
            _current = new AppSettings();
        }

        if (string.IsNullOrEmpty(_current!.Language))
            _current.Language = DetectDefaultLanguage();
        return _current;
    }

    private static string DetectDefaultLanguage()
    {
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        return culture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase)
            ? "zh-Hans"
            : "en";
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            AppPaths.EnsureCreated();
            var text = JsonSerializer.Serialize(settings, Options);
            File.WriteAllText(AppPaths.SettingsFile, text);
        }
        catch
        {
            // Settings persistence must never crash the UI.
        }
    }

    /// <summary>Coalesces the many property changes produced while editing settings into one write.</summary>
    public static void RequestSave()
    {
        if (_current is null)
            return;
        lock (Gate)
        {
            _pending = JsonSerializer.Serialize(_current, Options);
        }
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            await System.Threading.Tasks.Task.Delay(600);
            string? text;
            lock (Gate)
            {
                text = _pending;
                _pending = null;
            }
            if (text is null)
                return;
            try
            {
                File.WriteAllText(AppPaths.SettingsFile, text);
            }
            catch
            {
            }
        });
    }
}
