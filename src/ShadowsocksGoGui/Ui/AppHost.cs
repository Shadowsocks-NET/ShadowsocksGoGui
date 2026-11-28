using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    public static event EventHandler? ProfileChanged;
    public static event EventHandler? ProfilesChanged;
    public static event EventHandler? UiSettingsChanged;

    public static void Initialize()
    {
        AppPaths.EnsureCreated();
        Settings = AppSettingsStore.Load();
        Loc.SetLanguage(string.IsNullOrWhiteSpace(Settings.Language) ? Loc.ZhHans : Settings.Language);
        Settings.Language = Loc.Language;

        var names = ProfileStore.List().Where(p => !p.IsBroken).Select(p => p.Name).ToList();
        var initial = Settings.LastProfile;
        if (string.IsNullOrEmpty(initial) || !names.Contains(initial))
            initial = names.FirstOrDefault();
        SelectProfile(initial, force: true);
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

    public static void SelectProfile(string? name, bool force = false)
    {
        if (!force && name == CurrentProfileName && CurrentConfig is not null)
            return;

        if (CurrentConfig is not null && !string.IsNullOrEmpty(CurrentProfileName) && name != CurrentProfileName)
        {
            try { ProfileStore.Save(CurrentProfileName, CurrentConfig); }
            catch { }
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
        ProfileChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void NotifyProfilesChanged() => ProfilesChanged?.Invoke(null, EventArgs.Empty);

    public static void RaiseUiSettingsChanged() => UiSettingsChanged?.Invoke(null, EventArgs.Empty);

    public static void SaveCurrent()
    {
        if (CurrentConfig is null || string.IsNullOrEmpty(CurrentProfileName))
            return;
        ProfileStore.Save(CurrentProfileName, CurrentConfig);
    }

    public static string? CurrentProfilePath =>
        string.IsNullOrEmpty(CurrentProfileName) ? null : ProfileStore.PathFor(CurrentProfileName);

    public static void CreateProfile(string name, ProfileTemplate template)
    {
        var created = ProfileStore.Create(name, template);
        NotifyProfilesChanged();
        SelectProfile(created, force: true);
    }

    public static void DeleteProfile(string name)
    {
        ProfileStore.Delete(name);
        if (name == CurrentProfileName)
        {
            var remaining = ProfileStore.List().Where(p => !p.IsBroken).Select(p => p.Name).ToList();
            SelectProfile(remaining.FirstOrDefault(), force: true);
        }
        NotifyProfilesChanged();
    }

    public static void RenameProfile(string oldName, string newName)
    {
        var renamed = ProfileStore.Rename(oldName, newName);
        if (CurrentProfileName == oldName)
            SelectProfile(renamed, force: true);
        NotifyProfilesChanged();
    }

    public static void DuplicateProfile(string source)
    {
        var copy = ProfileStore.Copy(source, Loc.T("profiles.duplicateName").Replace("{0}", source));
        NotifyProfilesChanged();
        SelectProfile(copy, force: true);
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
