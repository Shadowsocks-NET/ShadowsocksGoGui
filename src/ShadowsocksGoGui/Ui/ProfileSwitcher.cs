using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Models;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Ui;

public sealed record CoreStartOutcome(bool Started, bool Cancelled = false, string? Error = null);

public sealed record ProfileSwitchOutcome(bool WasRunning, CoreStartOutcome Start);

/// <summary>
/// Changes the active profile. If a core process is running, it is stopped first and
/// started again with the newly selected profile, so the process always matches the UI.
/// </summary>
public static class ProfileSwitcher
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<ProfileSwitchOutcome> SwitchAsync(
        string? name, Window? owner = null, Action<string>? status = null)
    {
        if (string.IsNullOrWhiteSpace(name) || name == AppHost.CurrentProfileName)
            return new ProfileSwitchOutcome(false, new CoreStartOutcome(false));

        await Gate.WaitAsync();
        var proxyTransferred = false;
        try
        {
            if (name == AppHost.CurrentProfileName)
                return new ProfileSwitchOutcome(false, new CoreStartOutcome(false));

            var wasRunning = AppHost.Core.IsRunning;
            try { AppHost.SaveCurrent(); } catch { }

            if (wasRunning)
            {
                status?.Invoke(Loc.T("ui.switchingProfile"));
                await AppHost.Core.StopAsync(keepSystemProxy: true);
            }

            AppHost.SelectProfile(name);

            if (!wasRunning)
                return new ProfileSwitchOutcome(false, new CoreStartOutcome(false));

            var start = await StartCurrentCoreAsync(owner, status);
            proxyTransferred = start.Started;
            return new ProfileSwitchOutcome(true, start);
        }
        finally
        {
            if (!proxyTransferred && !AppHost.Core.IsRunning)
                SystemProxyService.Disable();
            Gate.Release();
        }
    }

    /// <summary>Starts the current profile and reports errors through the supplied UI hooks.</summary>
    public static async Task<CoreStartOutcome> StartCurrentAsync(
        Window? owner = null, Action<string>? status = null)
    {
        await Gate.WaitAsync();
        try
        {
            return await StartCurrentCoreAsync(owner, status);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Stops and restarts the active profile seamlessly while keeping the system proxy active.</summary>
    public static async Task<CoreStartOutcome> RestartCurrentAsync(
        Window? owner = null, Action<string>? status = null)
    {
        await Gate.WaitAsync();
        var proxyTransferred = false;
        try
        {
            var wasRunning = AppHost.Core.IsRunning;
            try { AppHost.SaveCurrent(); } catch { }

            if (wasRunning)
            {
                status?.Invoke(Loc.T("ui.restarting"));
                await AppHost.Core.StopAsync(keepSystemProxy: true);
            }

            var start = await StartCurrentCoreAsync(owner, status);
            proxyTransferred = start.Started;
            return start;
        }
        finally
        {
            if (!proxyTransferred && !AppHost.Core.IsRunning)
                SystemProxyService.Disable();
            Gate.Release();
        }
    }

    /// <summary>Stops the running core serialized against profile switches and starts.</summary>
    public static async Task StopCurrentAsync()
    {
        await Gate.WaitAsync();
        try
        {
            AppHost.ClearRestartNeeded();
            await AppHost.Core.StopAsync();
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<CoreStartOutcome> StartCurrentCoreAsync(
        Window? owner, Action<string>? status)
    {
        var name = AppHost.CurrentProfileName;
        var cfg = AppHost.CurrentConfig;
        if (name is null || cfg is null)
            return new CoreStartOutcome(false, Error: AppHost.LoadError ?? Loc.T("ui.noProfiles"));

        try { AppHost.SaveCurrent(); } catch { }

        var core = CoreService.LocateExecutable(AppHost.Settings);
        var errors = ConfigValidator.Validate(cfg, CoreService.GetCoreDirectory(core))
            .Where(i => i.Severity == IssueSeverity.Error)
            .ToList();
        if (errors.Count > 0)
        {
            if (owner is null)
                return new CoreStartOutcome(false, Error: Loc.F("home.profileNeedsAttention", errors.Count));

            var proceed = await Dialogs.ConfirmAsync(owner, Loc.T("profiles.validationTitle"),
                Loc.F("home.profileNeedsAttention", errors.Count) + "\n\n" +
                string.Join("\n", errors.Take(5).Select(i => "• " + i.Message)),
                "ui.startAnyway");
            if (!proceed)
                return new CoreStartOutcome(false, Cancelled: true, Error: Loc.T("ui.notRunning"));
        }

        if (core.Length == 0)
        {
            var error = Loc.T("home.coreNotFound") + " — " + Loc.T("home.coreHint");
            if (owner is not null)
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), Loc.T("home.coreNotFound"), Loc.T("home.coreHint"));
            return new CoreStartOutcome(false, Error: error);
        }

        status?.Invoke(Loc.T("ui.starting"));
        var coreProxyUri = SystemProxyService.ResolveHttpProxyUri(cfg);
        var proxyEndpoint = AppHost.Settings.SyncSystemProxy ? SystemProxyService.ResolveEndpoint(cfg) : null;
        var result = await AppHost.Core.StartAsync(
            core, ProfileStore.PathFor(name), AppHost.Settings.LogLevel, proxyEndpoint, coreProxyUri: coreProxyUri);
        if (!result.Success)
        {
            if (owner is not null)
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), result.Message, Loc.T("home.coreHint"));
            return new CoreStartOutcome(false, Error: result.Message);
        }

        AppHost.RecordRunningConfigSnapshot(name, cfg);
        return new CoreStartOutcome(true);
    }
}
