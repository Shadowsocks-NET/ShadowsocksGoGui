using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Models;
using ShadowsocksGoGui.Services;
using ShadowsocksGoGui.Ui.Pages;

namespace ShadowsocksGoGui.Ui;

/// <summary>Shell window: header with core status and the five functional tabs.</summary>
public sealed class MainWindow : Window
{
    private readonly TabControl _tabs = new();
    private readonly TextBlock _coreStatus = UiKit.Text("", "caption", wrap: true);
    private readonly TextBlock _appTitle;
    private readonly TextBlock _appTagline;
    private readonly Button _settingsLink;
    private readonly Dictionary<int, Control> _pageCache = new();
    private readonly CoreCrashWatchdog _watchdog = new();
    private CancellationTokenSource? _watchdogCts;
    private bool _rebuildPending;
    private bool _versionBusy;
    private bool _versionRefreshQueued;
    private bool _exitRequested;
    private bool _shutdownStarted;
    private bool _shutdownCompleted;
    private bool _firstOpened;
    private TrayIconController? _tray;

    public bool CanHideToTray => _tray is { IsVisible: true };

    public MainWindow()
    {
        Diag.Log("MainWindow: start");
        Title = Loc.T("app.title");
        try
        {
            using var iconStream = AssetLoader.Open(new Uri("avares://ShadowsocksGoGui/Assets/app.png"));
            Icon = new WindowIcon(iconStream);
        }
        catch
        {
            // A missing icon must never prevent the window from opening.
        }
        Width = 1240;
        Height = 880;
        MinWidth = 1000;
        MinHeight = 680;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _appTitle = UiKit.Text(Loc.T("app.title"), null, size: 22);
        _appTitle.FontWeight = FontWeight.Bold;
        _appTagline = UiKit.Text(Loc.T("app.tagline"), "caption", wrap: true);
        var titleStack = new StackPanel { Spacing = 2 };
        titleStack.Children.Add(_appTitle);
        titleStack.Children.Add(_appTagline);

        var statusStack = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right };
        statusStack.Children.Add(_coreStatus);
        _settingsLink = UiKit.Button("tab.settings", () => _tabs.SelectedIndex = 4, "link");
        statusStack.Children.Add(_settingsLink);

        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(titleStack, 0);
        Grid.SetColumn(statusStack, 1);
        headerGrid.Children.Add(titleStack);
        headerGrid.Children.Add(statusStack);

        var header = UiKit.Card(headerGrid, pad: 16);
        header.Margin = new Thickness(0, 0, 0, 12);

        _tabs.HorizontalAlignment = HorizontalAlignment.Stretch;
        _tabs.VerticalAlignment = VerticalAlignment.Stretch;
        _tabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, _tabs))
                return;
            var index = _tabs.SelectedIndex;
            if (index < 0)
                return;
            EnsurePage(index);
            Dispatcher.UIThread.Post(() =>
            {
                if (_shutdownStarted)
                    return;
                var current = _tabs.SelectedIndex;
                if (current >= 0)
                    ReleasePagesExcept(current);
            }, DispatcherPriority.Background);
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(18) };
        Grid.SetRow(header, 0);
        Grid.SetRow(_tabs, 1);
        root.Children.Add(header);
        root.Children.Add(_tabs);
        Content = root;

        BuildTabs(0);
        Diag.Log("MainWindow: tabs built");

        Loc.Changed += OnLanguageChanged;
        AppHost.UiSettingsChanged += OnUiSettingsChanged;
        AppHost.TraySettingsChanged += OnTraySettingsChanged;
        AppHost.ProfileChanged += OnProfileChanged;
        AppHost.Core.StateChanged += OnCoreStateChanged;
        AppHost.Core.UnexpectedExit += OnCoreUnexpectedExit;
        if (Application.Current is { } app)
            app.ActualThemeVariantChanged += OnThemeVariantChanged;
        ApplyTraySettings();
        Opened += (_, _) =>
        {
            Diag.Log("MainWindow: opened");
            if (_firstOpened)
            {
                if (WindowState != WindowState.Minimized)
                    FitToScreen();
                return;
            }
            _firstOpened = true;
            if ((StartupOptions.StartMinimized || AppHost.Settings.StartMinimized) && _tray is { IsVisible: true })
            {
                Diag.Log("MainWindow: start hidden in tray");
                Hide();
            }
            else
            {
                FitToScreen();
            }
            _ = RefreshCoreStatusAsync();
            _ = StartupSequenceAsync();
            _ = CleanupOldBackupAsync();
        };
        Closing += (_, e) =>
        {
            var forceExit = _exitRequested ||
                            e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown;
            if (!forceExit && AppHost.Settings.CloseToTray && _tray is { IsVisible: true })
            {
                e.Cancel = true;
                Hide();
                Diag.Log("MainWindow: hidden to tray");
                return;
            }

            if (_shutdownCompleted || e.CloseReason == WindowCloseReason.OSShutdown)
            {
                UnsubscribeEvents();
                DisposePages();
                DisposeTray();
                return;
            }

            // Shutdown calls async APIs (stopping the core). Blocking the UI thread here would
            // deadlock: the awaited continuation has to run on this very thread.
            e.Cancel = true;
            _ = ShutdownAsync();
        };
        Closed += (_, _) => UnsubscribeEvents();
        UpdateTitle();
    }

    private void UnsubscribeEvents()
    {
        Loc.Changed -= OnLanguageChanged;
        AppHost.UiSettingsChanged -= OnUiSettingsChanged;
        AppHost.TraySettingsChanged -= OnTraySettingsChanged;
        AppHost.ProfileChanged -= OnProfileChanged;
        AppHost.Core.StateChanged -= OnCoreStateChanged;
        AppHost.Core.UnexpectedExit -= OnCoreUnexpectedExit;
        CancelWatchdog();
        if (Application.Current is { } app)
            app.ActualThemeVariantChanged -= OnThemeVariantChanged;
    }

    public void PrepareForOsShutdown()
    {
        _exitRequested = true;
        _shutdownStarted = true;
        UnsubscribeEvents();
        DisposePages();
        DisposeTray();
    }

    public void FlushEditorsOnExit()
    {
        DisposePages();
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e)
    {
        if (!_shutdownStarted)
            ScheduleRebuild();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!_shutdownStarted)
            ScheduleRebuild();
    }

    private void OnUiSettingsChanged(object? sender, EventArgs e)
    {
        if (!_shutdownStarted)
            ScheduleRebuild();
    }

    private void OnTraySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_shutdownStarted)
                ApplyTraySettings();
        });

    private void OnProfileChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_shutdownStarted)
                return;
            CancelWatchdog();
            _watchdog.Reset();
            UpdateTitle();
            _ = RefreshCoreStatusAsync();
        });

    private void OnCoreStateChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_shutdownStarted)
                return;
            if (AppHost.Core.IsRunning)
                CancelWatchdog();
            _ = RefreshCoreStatusAsync();
        });

    private void CancelWatchdog()
    {
        var cts = Interlocked.Exchange(ref _watchdogCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    private void OnCoreUnexpectedExit(object? sender, int? exitCode) =>
        Dispatcher.UIThread.Post(() => _ = HandleUnexpectedExitAsync(exitCode));

    private async Task HandleUnexpectedExitAsync(int? exitCode)
    {
        if (_shutdownStarted || AppHost.Core.IsRunning)
            return;

        var codeText = exitCode?.ToString() ?? "?";
        if (!AppHost.Settings.AutoRestartCoreOnCrash)
        {
            AppHost.Core.AppendGuiLog($"core exited unexpectedly (code {codeText}); auto-restart is disabled");
            ShowFromTray();
            await Dialogs.InfoAsync(this, Loc.T("watchdog.crashedTitle"), Loc.F("watchdog.crashedBody", codeText));
            return;
        }

        var decision = _watchdog.RecordCrash(DateTime.UtcNow);
        if (!decision.ShouldRestart)
        {
            AppHost.Core.AppendGuiLog($"core crashed {decision.MaxAttempts} times rapidly; stopping auto-restart");
            ShowFromTray();
            await Dialogs.InfoAsync(this, Loc.T("watchdog.exhaustedTitle"), Loc.T("watchdog.exhaustedBody"));
            return;
        }

        CancelWatchdog();
        var cts = new CancellationTokenSource();
        _watchdogCts = cts;
        var delaySeconds = Math.Max(1, (int)Math.Ceiling(decision.Delay.TotalSeconds));
        var notice = Loc.F("watchdog.restarting", codeText, delaySeconds, decision.Attempt, decision.MaxAttempts);
        AppHost.Core.AppendGuiLog(notice);
        Diag.Log($"Watchdog: {notice}");

        try
        {
            await Task.Delay(decision.Delay, cts.Token);
            if (_shutdownStarted || cts.IsCancellationRequested || AppHost.Core.IsRunning || !AppHost.Settings.AutoRestartCoreOnCrash)
                return;

            var outcome = await ProfileSwitcher.StartCurrentAsync(null, null);
            if (_shutdownStarted || cts.IsCancellationRequested)
                return;

            if (!outcome.Started)
            {
                Diag.Log($"Watchdog: restart attempt {decision.Attempt} failed: {outcome.Error}");
                await HandleUnexpectedExitAsync(null);
            }
            else
            {
                AppHost.Core.AppendGuiLog($"auto-restart succeeded (attempt {decision.Attempt}/{decision.MaxAttempts})");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Diag.Exception("MainWindow.Watchdog", ex);
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _watchdogCts, null, cts), cts))
                cts.Dispose();
        }
    }

    private void ScheduleRebuild()
    {
        if (_rebuildPending || _shutdownStarted)
            return;
        _rebuildPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _rebuildPending = false;
            if (_shutdownStarted)
                return;
            BuildTabs(Math.Max(0, _tabs.SelectedIndex));
        });
    }

    private void BuildTabs(int selected)
    {
        DisposePages();
        _tabs.Items.Clear();

        AddTab("tab.home", "tab.home.desc", 0);
        AddTab("tab.profiles", "tab.profiles.desc", 1);
        AddTab("tab.rules", "tab.rules.desc", 2);
        AddTab("tab.subs", "tab.subs.desc", 3);
        AddTab("tab.settings", "tab.settings.desc", 4);

        _tabs.SelectedIndex = Math.Clamp(selected, 0, _tabs.Items.Count - 1);
        EnsurePage(_tabs.SelectedIndex);
        _appTitle.Text = Loc.T("app.title");
        _appTagline.Text = Loc.T("app.tagline");
        _settingsLink.Content = Loc.T("tab.settings");
        Title = Loc.T("app.title");
        UpdateTitle();
        _ = RefreshCoreStatusAsync();
    }

    private void EnsurePage(int index)
    {
        if (index < 0 || index >= _tabs.Items.Count || _pageCache.ContainsKey(index))
            return;
        Control page;
        try
        {
            Diag.Log($"MainWindow: creating page {index}");
            page = index switch
            {
                0 => new HomePage(),
                1 => new ProfilesPage(),
                2 => new RuleSetsPage(),
                3 => new SubscriptionsPage(),
                _ => new SettingsPage(),
            };
        }
        catch (Exception ex)
        {
            Diag.Exception($"Build page {index}", ex);
            page = UiKit.Card(new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    UiKit.Key("ui.error", "sectionTitle"),
                    UiKit.Text(ex.Message, "caption", wrap: true),
                    UiKit.Text(ex.ToString(), "mono", wrap: true),
                },
            });
        }
        _pageCache[index] = page;
        if (_tabs.Items[index] is TabItem tab)
            tab.Content = page;
        Diag.Log($"MainWindow: page {index} ready");
    }

    private void ReleasePagesExcept(int keep)
    {
        foreach (var index in _pageCache.Keys.ToList())
        {
            if (index == keep)
                continue;
            var page = _pageCache[index];
            if (index < _tabs.Items.Count && _tabs.Items[index] is TabItem tab)
                tab.Content = null;
            if (page is IDisposable disposable)
            {
                try { disposable.Dispose(); }
                catch { }
            }
            _pageCache.Remove(index);
            Diag.Log($"MainWindow: released page {index}");
        }
    }

    private void FitToScreen()
    {
        try
        {
            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (screen is null)
                return;
            var area = screen.WorkingArea;
            var scale = screen.Scaling <= 0 ? 1.0 : screen.Scaling;
            Diag.Log($"FitToScreen: area={area.Width}x{area.Height} scaling={screen.Scaling} window={Width}x{Height}");
            var maxWidth = area.Width / scale - 24;
            var maxHeight = area.Height / scale - 24;
            Width = Math.Min(Width, maxWidth);
            Height = Math.Min(Height, maxHeight);
            Diag.Log($"FitToScreen: new={Width}x{Height}");
        }
        catch (Exception ex)
        {
            Diag.Exception("FitToScreen", ex);
        }
    }

    private void AddTab(string titleKey, string descKey, int index)
    {
        var header = new TextBlock { Text = Loc.T(titleKey), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(header, Loc.T(descKey));
        _tabs.Items.Add(new TabItem { Header = header, Tag = index });
    }

    private void UpdateTitle()
    {
        Title = AppHost.CurrentProfileName is { Length: > 0 } name
            ? $"{Loc.T("app.title")} — {name}"
            : Loc.T("app.title");
    }

    private void DisposePages()
    {
        foreach (var page in _pageCache.Values)
        {
            if (page is IDisposable disposable)
            {
                try { disposable.Dispose(); }
                catch { }
            }
        }
        _pageCache.Clear();
    }

    private void ApplyTraySettings()
    {
        if (!OperatingSystem.IsWindows() || !AppHost.Settings.EnableTrayIcon)
        {
            DisposeTray();
            return;
        }
        if (_tray is { IsVisible: true })
        {
            _tray.UpdateState();
            return;
        }

        DisposeTray();
        try
        {
            _tray = new TrayIconController(
                ShowFromTray,
                ExitApplication,
                StartCoreFromTrayAsync,
                StopCoreFromTrayAsync,
                SwitchProfileFromTrayAsync);
            Diag.Log("MainWindow: tray icon created");
        }
        catch (Exception ex)
        {
            Diag.Exception("MainWindow: tray icon", ex);
            _tray = null;
        }
    }

    private void DisposeTray()
    {
        if (_tray is null)
            return;
        try { _tray.Dispose(); }
        catch { }
        _tray = null;
        Diag.Log("MainWindow: tray icon disposed");
    }

    public void ShowFromTray()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>
    /// Persists state, stops the core without blocking the UI thread and then closes the window
    /// for real. The second pass through <see cref="Window.Closing"/> sees <see cref="_shutdownCompleted"/>.
    /// </summary>
    private async Task ShutdownAsync()
    {
        if (_shutdownStarted)
            return;
        _shutdownStarted = true;
        UnsubscribeEvents();
        try
        {
            DisposePages();
            AppHost.SaveCurrent();
            AppSettingsStore.Flush();
            await AppHost.Core.StopAsync();
        }
        catch (Exception ex)
        {
            Diag.Exception("MainWindow.Shutdown", ex);
        }
        finally
        {
            DisposeTray();
            _shutdownCompleted = true;
            // Leave the current Closing call stack before closing the window again.
            Dispatcher.UIThread.Post(Close);
        }
    }

    private void ExitApplication()
    {
        if (_exitRequested)
            return;
        _exitRequested = true;
        Diag.Log("MainWindow: exit from tray");
        _ = ShutdownAsync();
    }

    /// <summary>Closes the window without hiding to tray, used by the self-updater.</summary>
    public void CloseForUpdate()
    {
        _exitRequested = true;
        DisposeTray();
        Close();
    }

    private async Task StartCoreFromTrayAsync()
    {
        var outcome = await ProfileSwitcher.StartCurrentAsync(null, null);
        if (outcome is { Started: false, Cancelled: false, Error: { Length: > 0 } error })
        {
            Diag.Log($"MainWindow: tray start core failed: {error}");
            ShowFromTray();
            await Dialogs.InfoAsync(this, Loc.T("ui.error"), error, Loc.T("home.coreHint"));
        }
    }

    private async Task StopCoreFromTrayAsync()
    {
        await ProfileSwitcher.StopCurrentAsync();
    }

    private async Task SwitchProfileFromTrayAsync(string name)
    {
        var outcome = await ProfileSwitcher.SwitchAsync(name, null, null);
        if (outcome.Start is { Started: false, Cancelled: false, Error: { Length: > 0 } error })
        {
            Diag.Log($"MainWindow: tray profile switch failed: {error}");
            ShowFromTray();
            await Dialogs.InfoAsync(this, Loc.T("ui.error"), error, Loc.T("home.coreHint"));
        }
    }

    private async Task StartupAutoConnectAsync()
    {
        if (!AppHost.Settings.AutoConnectOnStartup || AppHost.Core.IsRunning || AppHost.CurrentConfig is null)
            return;
        Diag.Log($"MainWindow: auto-connect startup profile '{AppHost.CurrentProfileName}'");
        var outcome = await ProfileSwitcher.StartCurrentAsync(null, null);
        if (outcome is { Started: false, Error: { Length: > 0 } error })
            Diag.Log($"MainWindow: auto-connect failed: {error}");
    }

    /// <summary>
    /// The updater overwrites the same .old path every time; remove it once the new
    /// executable has stayed up long enough to be considered a successful start.
    /// </summary>
    private async Task CleanupOldBackupAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(4));
        var backup = AppUpdateService.OldBackupPath;
        if (string.IsNullOrEmpty(backup) || !File.Exists(backup))
            return;

        if (AppUpdateService.TryDeleteOldBackup(out var error))
            Diag.Log($"MainWindow: removed old update backup '{backup}'");
        else
            Diag.Log($"MainWindow: could not remove old update backup '{backup}': {error}");
    }

    private async Task RefreshCoreStatusAsync()
    {
        if (_shutdownStarted)
            return;
        if (_versionBusy)
        {
            _versionRefreshQueued = true;
            return;
        }
        _versionBusy = true;
        try
        {
            do
            {
                _versionRefreshQueued = false;
                if (_shutdownStarted)
                    return;
                var core = CoreService.LocateExecutable(AppHost.Settings);
                if (core.Length == 0)
                {
                    _coreStatus.Text = Loc.T("home.coreNotFound");
                    _coreStatus.Foreground = new SolidColorBrush(Color.Parse("#D97706"));
                    continue;
                }
                var version = await CoreService.GetVersionAsync(core);
                if (_shutdownStarted)
                    return;
                var running = AppHost.Core.IsRunning;
                _coreStatus.Text = (version.Length > 0 ? version : "shadowsocks-go") +
                                   (running ? " · " + Loc.T("ui.running") : "");
                _coreStatus.Foreground = new SolidColorBrush(Color.Parse(running ? "#16A34A" : "#6B7280"));
            } while (_versionRefreshQueued && !_shutdownStarted);
        }
        finally
        {
            _versionBusy = false;
        }
    }

    private bool CanRunStartupNetworkChecks() =>
        StartupNetworkGate.CanRun(
            AppHost.Core.IsRunning,
            SystemProxyService.IsSupported,
            AppHost.Settings.SyncSystemProxy,
            // The registry write alone is not enough: requests must have an explicit
            // HTTP proxy to follow (SOCKS5-only profiles cannot carry .NET traffic).
            SystemProxyService.IsActive && CoreWebProxy.Current is not null);

    private async Task StartupSequenceAsync()
    {
        // Connect first; never let update/subscription requests reveal the real IP before
        // the proxy is actually up.
        await StartupAutoConnectAsync();
        if (!CanRunStartupNetworkChecks())
        {
            Diag.Log("Startup: skipping network checks; core or proxy is not ready");
            return;
        }

        await Task.Delay(TimeSpan.FromSeconds(5));
        if (!CanRunStartupNetworkChecks())
        {
            Diag.Log("Startup: skipping network checks; core or proxy stopped during startup delay");
            return;
        }
        if (AppHost.Settings.AutoCheckCoreUpdates)
            _ = StartupUpdateCheckAsync();
        if (AppHost.Settings.CheckSubscriptionUpdatesOnStartup)
            _ = StartupSubscriptionCheckAsync();
    }

    private async Task StartupUpdateCheckAsync()
    {
        if (!AppHost.Settings.AutoCheckCoreUpdates || !CanRunStartupNetworkChecks())
            return;
        try
        {
            var core = CoreService.LocateExecutable(AppHost.Settings);
            var version = core.Length > 0 ? await CoreService.GetVersionAsync(core) : "";
            var release = await CoreService.CheckLatestReleaseAsync(version);
            if (release is null || !release.HasUpdate)
                return;
            if (AppHost.Settings.AutoDownloadCoreUpdates && release.AssetUrl is not null)
            {
                // On Windows a running bundled core executable cannot be replaced in place;
                // skip downloading ~10 MB on startup if the swap would inevitably fail.
                if (OperatingSystem.IsWindows() &&
                    AppHost.Core.IsRunning &&
                    string.Equals(core, AppPaths.BundledCorePath, StringComparison.OrdinalIgnoreCase))
                {
                    Diag.Log($"Startup: core update {release.TagName} available; skipping automatic download while bundled core is running on Windows");
                    return;
                }
                var (ok, message) = await AppHost.Core.DownloadCoreAsync(release);
                Diag.Log(ok
                    ? $"Startup: auto-downloaded core {message}"
                    : $"Startup: auto-download core failed: {message}");
                await RefreshCoreStatusAsync();
            }
        }
        catch
        {
        }
    }

    private async Task StartupSubscriptionCheckAsync()
    {
        if (!AppHost.Settings.CheckSubscriptionUpdatesOnStartup)
            return;
        foreach (var sub in SubscriptionService.All().ToArray())
        {
            if (!CanRunStartupNetworkChecks())
                return;
            try { await SubscriptionService.UpdateAsync(sub); }
            catch { }
        }
    }
}
