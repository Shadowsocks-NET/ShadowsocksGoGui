using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Styling;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Models;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Ui;

/// <summary>Application-wide state shared by the pages: settings, core process and the active profile.</summary>
public static class AppHost
{
    public static AppSettings Settings { get; private set; } = new();
    public static CoreService Core { get; } = new();

    public static string? CurrentProfileName { get; private set; }
    public static ConfigFile? CurrentConfig { get; private set; }
    public static string? LoadError { get; private set; }
    public static bool ActiveProfileModifiedWhileRunning { get; private set; }
    public static IReadOnlyList<ConfigDiffItem> RunningConfigDiffs { get; private set; } = Array.Empty<ConfigDiffItem>();
    public static IReadOnlySet<string> RunningConfigChangedPaths { get; private set; } = new HashSet<string>(StringComparer.Ordinal);
    private static string? _runningProfileName;
    private static string? _runningConfigSnapshot;

    internal static string? RunningProfileName => _runningProfileName;

    public static event EventHandler? ProfileChanged;
    public static event EventHandler? ProfilesChanged;
    public static event EventHandler? UiSettingsChanged;
    public static event EventHandler? TraySettingsChanged;
    public static event EventHandler? SeasonalSettingsChanged;
    public static event EventHandler? RestartNeededChanged;

    public static void Initialize()
    {
        // Before any HTTP request: outbound GUI requests resolve the running core's
        // local HTTP listener snapshot without touching mutable UI config collections.
        CoreWebProxy.Resolver = () => Core.ActiveHttpProxyUri;
        SystemProxyService.BypassProvider = () => Settings.SystemProxyBypass;
        Core.StateChanged += (_, _) =>
        {
            if (!Core.IsRunning)
                ClearRestartNeeded();
        };
        AppPaths.EnsureCreated();
        SystemProxyService.RestoreOrphanedSnapshot();
        Settings = AppSettingsStore.Load();
        Core.ConfigureFileLogging(Settings.CoreLogToFile, Settings.CoreLogRetentionDays);
        Loc.SetLanguage(string.IsNullOrWhiteSpace(Settings.Language) ? Loc.ZhHans : Settings.Language);
        Settings.Language = Loc.Language;

        if (!OperatingSystem.IsWindows())
        {
            Settings.EnableTrayIcon = false;
            Settings.CloseToTray = false;
            Settings.StartMinimized = false;
        }
        if (!Settings.EnableTrayIcon)
        {
            Settings.CloseToTray = false;
            Settings.StartMinimized = false;
        }
        if (Settings.StartupProfileMode is not ("last" or "fixed"))
            Settings.StartupProfileMode = "last";

        if (StartupService.IsSupported)
        {
            if (StartupService.IsEnabled)
            {
                Settings.AutoStartAtLogin = true;
                StartupService.UpdateCommandIfEnabled(Settings.StartMinimized);
            }
            else
            {
                Settings.AutoStartAtLogin = false;
            }
        }
        else
        {
            Settings.AutoStartAtLogin = false;
        }

        var names = ProfileStore.List().Where(p => !p.IsBroken).Select(p => p.Name).ToList();
        var initial = ResolveStartupProfile(names);
        SelectProfile(initial, force: true);
        Diag.Log($"AppHost: startup profile='{initial ?? "(none)"}' mode={Settings.StartupProfileMode} autoStart={Settings.AutoStartAtLogin} tray={Settings.EnableTrayIcon} closeToTray={Settings.CloseToTray}");
    }

    public static string? ResolveStartupProfile(IReadOnlyList<string>? names = null)
    {
        names ??= ProfileStore.List().Where(p => !p.IsBroken).Select(p => p.Name).ToList();
        if (Settings.StartupProfileMode == "fixed")
        {
            if (!string.IsNullOrEmpty(Settings.StartupProfile) && names.Contains(Settings.StartupProfile))
                return Settings.StartupProfile;
        }
        if (!string.IsNullOrEmpty(Settings.LastProfile) && names.Contains(Settings.LastProfile))
            return Settings.LastProfile;
        return names.FirstOrDefault();
    }

    public static void ApplyTheme()
    {
        if (Application.Current is null)
            return;
        Application.Current.RequestedThemeVariant = Settings.Theme switch
        {
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    public static void ApplyLanguage(string language)
    {
        Loc.SetLanguage(language);
        Settings.Language = Loc.Language;
    }

    public static IReadOnlyList<ProfileSummary> Profiles() => ProfileStore.List();

    public static void SelectProfile(string? name, bool force = false, bool saveCurrent = true)
    {
        if (!force && name == CurrentProfileName && CurrentConfig is not null)
            return;

        // Callers that are deleting or renaming the current profile must pass saveCurrent: false,
        // otherwise this write recreates the file that was just removed.
        if (saveCurrent && CurrentConfig is not null && !string.IsNullOrEmpty(CurrentProfileName)
            && name != CurrentProfileName)
        {
            try { ProfileStore.Save(CurrentProfileName, CurrentConfig); }
            catch (Exception ex) { Diag.Exception("AppHost.SelectProfile.Save", ex); }
        }

        CurrentProfileName = name;
        CurrentConfig = null;
        LoadError = null;

        if (!string.IsNullOrEmpty(name))
        {
            try
            {
                CurrentConfig = ProfileStore.Load(name);
            }
            catch (Exception ex)
            {
                LoadError = ex.Message;
            }
            Settings.LastProfile = name;
        }

        ChoiceHub.Attach(CurrentConfig);
        ProfileChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void ReloadCurrent()
    {
        if (string.IsNullOrEmpty(CurrentProfileName))
            return;
        try
        {
            CurrentConfig = ProfileStore.Load(CurrentProfileName);
            LoadError = null;
        }
        catch (Exception ex)
        {
            LoadError = ex.Message;
        }
        ChoiceHub.Attach(CurrentConfig);
        SyncRunningConfigModified(CurrentProfileName, CurrentConfig);
        ProfileChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void RecordRunningConfigSnapshot(string? profileName, ConfigFile? config)
    {
        _runningProfileName = profileName;
        _runningConfigSnapshot = config is null ? null : ConfigJson.Serialize(config);
        SetRunningDiffState(false, Array.Empty<ConfigDiffItem>());
    }

    public static void SyncRunningConfigModified(string? profileName, ConfigFile? config)
    {
        if (!Core.IsRunning || string.IsNullOrEmpty(profileName))
            return;
        if (_runningProfileName is not null && !string.Equals(profileName, _runningProfileName, StringComparison.Ordinal))
            return;
        if (_runningProfileName is null && !string.Equals(profileName, CurrentProfileName, StringComparison.Ordinal))
            return;
        var diffs = ComputeRunningConfigDiffs(_runningConfigSnapshot, config);
        var modified = _runningConfigSnapshot is null || config is null || diffs.Count > 0;
        SetRunningDiffState(modified, diffs);
    }

    internal static IReadOnlyList<ConfigDiffItem> ComputeRunningConfigDiffs(string? runningSnapshot, ConfigFile? currentConfig)
    {
        if (runningSnapshot is null || currentConfig is null)
            return Array.Empty<ConfigDiffItem>();
        return ConfigDiff.Compute(runningSnapshot, ConfigJson.Serialize(currentConfig));
    }

    internal static bool HasConfigDiverged(string? runningSnapshot, ConfigFile? currentConfig)
    {
        if (runningSnapshot is null || currentConfig is null)
            return true;
        return !string.Equals(ConfigJson.Serialize(currentConfig), runningSnapshot, StringComparison.Ordinal);
    }

    public static void MarkActiveProfileModified()
    {
        if (!Core.IsRunning)
            return;
        SetRunningDiffState(true, RunningConfigDiffs);
    }

    public static void ClearRestartNeeded()
    {
        if (!Core.IsRunning)
        {
            _runningProfileName = null;
            _runningConfigSnapshot = null;
        }
        SetRunningDiffState(false, Array.Empty<ConfigDiffItem>());
    }

    private static void SetRunningDiffState(bool modified, IReadOnlyList<ConfigDiffItem> diffs)
    {
        var prevModified = ActiveProfileModifiedWhileRunning;
        var prevDiffs = RunningConfigDiffs;

        ActiveProfileModifiedWhileRunning = modified;
        RunningConfigDiffs = diffs;
        RunningConfigChangedPaths = ConfigDiff.BuildChangedPathIndex(diffs);

        if (prevModified != modified || !DiffListsEqual(prevDiffs, diffs))
            RestartNeededChanged?.Invoke(null, EventArgs.Empty);
    }

    private static bool DiffListsEqual(IReadOnlyList<ConfigDiffItem> a, IReadOnlyList<ConfigDiffItem> b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a.Count != b.Count)
            return false;
        for (var i = 0; i < a.Count; i++)
            if (a[i] != b[i])
                return false;
        return true;
    }

    public static void NotifyProfilesChanged() => ProfilesChanged?.Invoke(null, EventArgs.Empty);

    public static void RaiseUiSettingsChanged() => UiSettingsChanged?.Invoke(null, EventArgs.Empty);

    public static void RaiseTraySettingsChanged() => TraySettingsChanged?.Invoke(null, EventArgs.Empty);

    public static void RaiseSeasonalSettingsChanged() => SeasonalSettingsChanged?.Invoke(null, EventArgs.Empty);

    public static void SaveCurrent()
    {
        if (CurrentConfig is null || string.IsNullOrEmpty(CurrentProfileName))
            return;
        ProfileStore.Save(CurrentProfileName, CurrentConfig);
    }

    public static string? CurrentProfilePath =>
        string.IsNullOrEmpty(CurrentProfileName) ? null : ProfileStore.PathFor(CurrentProfileName);

    /// <summary>Directory against which relative paths in core profiles are resolved.</summary>
    public static string CoreDirectory => CoreService.GetCoreDirectory(Settings);

    public static string CreateProfile(string name, ProfileTemplate template, bool activate = true)
    {
        var created = ProfileStore.Create(name, template);
        NotifyProfilesChanged();
        if (activate || CurrentProfileName is null)
            SelectProfile(created, force: true);
        return created;
    }

    public static async Task<bool> DeleteProfileAsync(string name)
    {
        var wasCurrent = name == CurrentProfileName;
        if (wasCurrent && Core.IsRunning)
            await Core.StopAsync();
        return DeleteProfile(name);
    }

    public static bool DeleteProfile(string name)
    {
        var wasCurrent = name == CurrentProfileName;
        if (!ProfileStore.Delete(name))
            return false;

        if (string.Equals(Settings.StartupProfile, name, StringComparison.Ordinal))
            Settings.StartupProfile = "";
        if (wasCurrent)
        {
            var remaining = ProfileStore.List().Where(p => !p.IsBroken).Select(p => p.Name).ToList();
            // No "save before switching" here: the file no longer exists and saving would bring it back.
            SelectProfile(remaining.FirstOrDefault(), force: true, saveCurrent: false);
        }
        NotifyProfilesChanged();
        return true;
    }

    public static string RenameProfile(string oldName, string newName)
    {
        // Flush unsaved edits into the old file first, then move it. Selecting the renamed
        // profile afterwards must not save under the old name, or a duplicate reappears.
        if (CurrentProfileName == oldName)
        {
            try { SaveCurrent(); }
            catch (Exception ex) { Diag.Exception("AppHost.RenameProfile.Save", ex); }
        }

        var renamed = ProfileStore.Rename(oldName, newName);
        if (string.Equals(_runningProfileName, oldName, StringComparison.Ordinal))
            _runningProfileName = renamed;
        if (string.Equals(Settings.StartupProfile, oldName, StringComparison.Ordinal))
            Settings.StartupProfile = renamed;
        if (CurrentProfileName == oldName)
            SelectProfile(renamed, force: true, saveCurrent: false);
        NotifyProfilesChanged();
        return renamed;
    }

    public static string DuplicateProfile(string source, bool activate = true)
    {
        var copy = ProfileStore.Copy(source, Loc.T("profiles.duplicateName").Replace("{0}", source));
        NotifyProfilesChanged();
        if (activate || CurrentProfileName is null)
            SelectProfile(copy, force: true);
        return copy;
    }

    public static void OpenInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = OperatingSystem.IsWindows()
                    ? "explorer.exe"
                    : OperatingSystem.IsMacOS() ? "open" : "xdg-open",
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(path);
            System.Diagnostics.Process.Start(psi);
        }
        catch
        {
        }
    }

    public static bool TryOpenTextFile(string path, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(path))
            return false;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = OperatingSystem.IsWindows()
                    ? "notepad.exe"
                    : OperatingSystem.IsMacOS() ? "open" : "xdg-open",
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(path);
            System.Diagnostics.Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static void OpenHttpsUrl(string url)
    {
        if (!SafeHttp.TryParseHttps(url, out var uri, out _))
            return;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri)
                {
                    UseShellExecute = true,
                });
            }
            else
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = OperatingSystem.IsMacOS() ? "open" : "xdg-open",
                    UseShellExecute = false,
                };
                psi.ArgumentList.Add(uri.AbsoluteUri);
                System.Diagnostics.Process.Start(psi);
            }
        }
        catch
        {
        }
    }

    public static void EnsureProfilesFolder() => Directory.CreateDirectory(AppPaths.ProfilesDir);
}
