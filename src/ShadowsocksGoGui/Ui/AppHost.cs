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

    public static event EventHandler? ProfileChanged;
    public static event EventHandler? ProfilesChanged;
    public static event EventHandler? UiSettingsChanged;
    public static event EventHandler? TraySettingsChanged;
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
        if (Core.IsRunning)
            MarkActiveProfileModified();
        ProfileChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void MarkActiveProfileModified()
    {
        if (!Core.IsRunning || ActiveProfileModifiedWhileRunning)
            return;
        ActiveProfileModifiedWhileRunning = true;
        RestartNeededChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void ClearRestartNeeded()
    {
        if (!ActiveProfileModifiedWhileRunning)
            return;
        ActiveProfileModifiedWhileRunning = false;
        RestartNeededChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void NotifyProfilesChanged() => ProfilesChanged?.Invoke(null, EventArgs.Empty);

    public static void RaiseUiSettingsChanged() => UiSettingsChanged?.Invoke(null, EventArgs.Empty);

    public static void RaiseTraySettingsChanged() => TraySettingsChanged?.Invoke(null, EventArgs.Empty);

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
        try
        {
            if (OperatingSystem.IsWindows())
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                System.Diagnostics.Process.Start("open", $"\"{path}\"");
            else
                System.Diagnostics.Process.Start("xdg-open", $"\"{path}\"");
        }
        catch
        {
        }
    }

    public static void EnsureProfilesFolder() => Directory.CreateDirectory(AppPaths.ProfilesDir);
}
