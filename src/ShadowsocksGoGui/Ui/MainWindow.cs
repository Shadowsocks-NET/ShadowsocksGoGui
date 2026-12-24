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
    private readonly Border _headerCard;
    private readonly SeasonalPixelIcon _seasonalIcon = new();
    private readonly SeasonalParticleCanvas _seasonalParticles = new();
    private readonly TextBlock _seasonalSplashText;
    private readonly Border _seasonalSplashBadge;
    private readonly ScaleTransform _seasonalSplashScale = new(1, 1);
    private readonly DispatcherTimer _seasonalPulseTimer;
    private readonly DispatcherTimer _seasonalDateTimer;
    private readonly Dictionary<int, Control> _pageCache = new();
    private readonly CoreCrashWatchdog _watchdog = new();
    private CancellationTokenSource? _watchdogCts;
    private SeasonalKind _activeSeason = SeasonalKind.None;
    private DateTime _lastSeasonDate;
    private int _splashIndex;
    private int _titleTapCount;
    private DateTime _lastTitleTapUtc;
    private bool _secretEggActive;
    private double _pulsePhase;
    private bool _rebuildPending;
    private bool _versionBusy;
    private bool _versionRefreshQueued;
    private bool _exitRequested;
    private bool _shutdownStarted;
    private bool _shutdownCompleted;
    private bool _firstOpened;
    private WindowIcon? _defaultIcon;
    private TrayIconController? _tray;

    public bool CanHideToTray => _tray is { IsVisible: true };

    public MainWindow()
    {
        Diag.Log("MainWindow: start");
        Title = Loc.T("app.title");
        try
        {
            using var iconStream = AssetLoader.Open(new Uri("avares://ShadowsocksGoGui/Assets/app.png"));
            _defaultIcon = new WindowIcon(iconStream);
            Icon = _defaultIcon;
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
        _appTitle.Cursor = UiKit.HandCursor;
        _appTitle.PointerPressed += (_, _) => OnTitleClicked();

        _seasonalSplashText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var splashTransform = new TransformGroup();
        splashTransform.Children.Add(_seasonalSplashScale);
        splashTransform.Children.Add(new RotateTransform(-3.5));
        _seasonalSplashBadge = new Border
        {
            Child = _seasonalSplashText,
            Padding = new Thickness(7, 2),
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 2),
            Cursor = UiKit.HandCursor,
            IsVisible = false,
            RenderTransform = splashTransform,
            RenderTransformOrigin = RelativePoint.Center,
        };
        _seasonalSplashBadge.PointerPressed += (_, _) => CycleSeasonalSplash();

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleRow.Children.Add(_seasonalIcon);
        titleRow.Children.Add(_appTitle);
        titleRow.Children.Add(_seasonalSplashBadge);

        _appTagline = UiKit.Text(Loc.T("app.tagline"), "caption", wrap: true);
        var titleStack = new StackPanel { Spacing = 2 };
        titleStack.Children.Add(titleRow);
        titleStack.Children.Add(_appTagline);

        var statusStack = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        statusStack.Children.Add(_coreStatus);
        _settingsLink = UiKit.Button("tab.settings", () => _tabs.SelectedIndex = 4, "link");
        statusStack.Children.Add(_settingsLink);

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(16),
        };
        Grid.SetColumn(titleStack, 0);
        Grid.SetColumn(statusStack, 1);
        headerGrid.Children.Add(titleStack);
        headerGrid.Children.Add(statusStack);

        var headerContent = new Grid();
        headerContent.Children.Add(_seasonalParticles);
        headerContent.Children.Add(headerGrid);

        _headerCard = UiKit.Card(headerContent, pad: 0);
        _headerCard.ClipToBounds = true;
        _headerCard.Margin = new Thickness(0, 0, 0, 12);

        _seasonalPulseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _seasonalPulseTimer.Tick += (_, _) =>
        {
            _pulsePhase += 0.14;
            var s = 1.0 + Math.Sin(_pulsePhase) * 0.045;
            _seasonalSplashScale.ScaleX = s;
            _seasonalSplashScale.ScaleY = s;
        };

        // Re-check once a minute so long-running/tray sessions switch themes right after midnight.
        _seasonalDateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _seasonalDateTimer.Tick += (_, _) =>
        {
            if (_shutdownStarted || _secretEggActive)
                return;
            var today = DateTime.Now.Date;
            if (today != _lastSeasonDate)
                ApplySeasonalTheme();
        };
        _seasonalDateTimer.Start();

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
            UpdatePageActivation(index);
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(18) };
        Grid.SetRow(_headerCard, 0);
        Grid.SetRow(_tabs, 1);
        root.Children.Add(_headerCard);
        root.Children.Add(_tabs);
        Content = root;

        BuildTabs(0);
        Diag.Log("MainWindow: tabs built");

        Loc.Changed += OnLanguageChanged;
        AppHost.UiSettingsChanged += OnUiSettingsChanged;
        AppHost.TraySettingsChanged += OnTraySettingsChanged;
        AppHost.SeasonalSettingsChanged += OnSeasonalSettingsChanged;
        AppHost.ProfileChanged += OnProfileChanged;
        AppHost.Core.StateChanged += OnCoreStateChanged;
        AppHost.Core.UnexpectedExit += OnCoreUnexpectedExit;
        PropertyChanged += OnWindowPropertyChanged;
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
        AppHost.SeasonalSettingsChanged -= OnSeasonalSettingsChanged;
        AppHost.ProfileChanged -= OnProfileChanged;
        AppHost.Core.StateChanged -= OnCoreStateChanged;
        AppHost.Core.UnexpectedExit -= OnCoreUnexpectedExit;
        PropertyChanged -= OnWindowPropertyChanged;
        _seasonalPulseTimer.Stop();
        _seasonalDateTimer.Stop();
        _seasonalParticles.Dispose();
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

    private void OnSeasonalSettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_shutdownStarted)
                return;
            _secretEggActive = false;
            ApplySeasonalTheme();
        });

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowStateProperty || e.Property == IsVisibleProperty)
            SyncSeasonalAnimation();
    }

    private void OnTitleClicked()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastTitleTapUtc).TotalMilliseconds > 1500)
            _titleTapCount = 0;
        _lastTitleTapUtc = now;
        _titleTapCount++;

        if (_titleTapCount < 5)
            return;

        _titleTapCount = 0;
        _secretEggActive = !_secretEggActive;
        _splashIndex = Random.Shared.Next(16);
        ApplySeasonalTheme();
    }

    private void CycleSeasonalSplash()
    {
        if (_activeSeason == SeasonalKind.None)
            return;
        _splashIndex++;
        UpdateSeasonalSplashText();
    }

    private void ApplySeasonalTheme()
    {
        var now = DateTime.Now;
        _lastSeasonDate = now.Date;
        var kind = _secretEggActive
            ? SeasonalKind.Secret
            : SeasonalTheme.Resolve(now, AppHost.Settings.SeasonalEasterEgg);

        _activeSeason = kind;
        _seasonalIcon.Kind = kind;
        var isDark = UiKit.IsDark;

        if (kind == SeasonalKind.None)
        {
            _headerCard.ClearValue(Border.BackgroundProperty);
            _headerCard.ClearValue(Border.BorderBrushProperty);
            _seasonalSplashBadge.IsVisible = false;
            _seasonalParticles.Configure(SeasonalKind.None, isDark);
            _appTitle.Text = Loc.T("app.title");
            ApplySeasonalIcons(SeasonalKind.None);
            SyncSeasonalAnimation();
            return;
        }

        var palette = SeasonalTheme.GetPalette(kind);
        var bgStart = Color.Parse(isDark ? palette.DarkBgStart : palette.LightBgStart);
        var bgEnd = Color.Parse(isDark ? palette.DarkBgEnd : palette.LightBgEnd);
        var borderColor = Color.Parse(isDark ? palette.DarkBorder : palette.LightBorder);
        var splashColor = Color.Parse(isDark ? palette.DarkSplash : palette.LightSplash);

        _headerCard.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(bgStart, 0),
                new GradientStop(bgEnd, 1),
            ],
        };
        _headerCard.BorderBrush = new SolidColorBrush(borderColor);

        _seasonalSplashText.Foreground = new SolidColorBrush(splashColor);
        _seasonalSplashBadge.Background = new SolidColorBrush(Color.FromArgb(isDark ? (byte)56 : (byte)42, splashColor.R, splashColor.G, splashColor.B));
        _seasonalSplashBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(isDark ? (byte)110 : (byte)90, splashColor.R, splashColor.G, splashColor.B));
        _seasonalSplashBadge.IsVisible = true;

        _appTitle.Text = SeasonalTheme.FormatTitleForEasterEgg(Loc.T("app.title"), kind, _splashIndex);
        UpdateSeasonalSplashText();
        _seasonalParticles.Configure(kind, isDark);
        ApplySeasonalIcons(kind);
        SyncSeasonalAnimation();
    }

    private void ApplySeasonalIcons(SeasonalKind kind)
    {
        try
        {
            var icon = kind == SeasonalKind.None
                ? _defaultIcon
                : SeasonalIconFactory.GetWindowIcon(kind) ?? _defaultIcon;
            if (icon is not null)
                Icon = icon;
        }
        catch (Exception ex)
        {
            Diag.Exception("MainWindow.SeasonalIcon", ex);
        }
        _tray?.SetSeason(kind);
    }

    private void UpdateSeasonalSplashText()
    {
        if (_activeSeason == SeasonalKind.None)
            return;
        _seasonalSplashText.Text = SeasonalTheme.PickSplash(_activeSeason, Loc.IsChinese, _splashIndex);
        var nameKey = SeasonalTheme.NameKey(_activeSeason);
        var tip = nameKey.Length > 0
            ? $"{Loc.T(nameKey)} · {Loc.T("seasonal.clickHint")}"
            : Loc.T("seasonal.clickHint");
        ToolTip.SetTip(_seasonalSplashBadge, tip);
        if (_activeSeason == SeasonalKind.Secret)
            _appTitle.Text = SeasonalTheme.FormatTitleForEasterEgg(Loc.T("app.title"), _activeSeason, _splashIndex);
    }

    private void SyncSeasonalAnimation()
    {
        var active = !_shutdownStarted && IsVisible && WindowState != WindowState.Minimized && _activeSeason != SeasonalKind.None;
        _seasonalParticles.SetHostActive(active);
        if (active)
        {
            _seasonalPulseTimer.Start();
        }
        else
        {
            _seasonalPulseTimer.Stop();
            _seasonalSplashScale.ScaleX = 1;
            _seasonalSplashScale.ScaleY = 1;
        }
    }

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
        UpdatePageActivation(_tabs.SelectedIndex);
        _appTitle.Text = Loc.T("app.title");
        _appTagline.Text = Loc.T("app.tagline");
        _settingsLink.Content = Loc.T("tab.settings");
        Title = Loc.T("app.title");
        UpdateTitle();
        ApplySeasonalTheme();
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

    private void UpdatePageActivation(int activeIndex)
    {
        if (_pageCache.TryGetValue(0, out var home) && home is HomePage homePage)
            homePage.SetActive(activeIndex == 0);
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
            _tray.SetSeason(_activeSeason);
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
    /// The updater overwrites the same backup path every time; remove it once the new
    /// build has stayed up long enough to be considered a successful start.
    /// </summary>
    private async Task CleanupOldBackupAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(4));
        if (!AppUpdateService.HasOldBackup)
            return;

        if (AppUpdateService.TryDeleteOldBackup(out var error))
            Diag.Log("MainWindow: removed old update backup");
        else
            Diag.Log($"MainWindow: could not remove old update backup: {error}");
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
                    _coreStatus.Foreground = UiKit.WarningSolidBrush;
                    continue;
                }
                var version = await CoreService.GetVersionAsync(core);
                if (_shutdownStarted)
                    return;
                var running = AppHost.Core.IsRunning;
                _coreStatus.Text = (version.Length > 0 ? version : "shadowsocks-go") +
                                   (running ? " · " + Loc.T("ui.running") : "");
                _coreStatus.Foreground = running ? UiKit.SuccessSolidBrush : UiKit.SecondaryBrush;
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
        var subs = SubscriptionService.All();
        if (subs.Count == 0)
            return;

        var anyUpdated = false;
        using var gate = new SemaphoreSlim(3, 3);
        var tasks = new List<Task>(subs.Count);
        foreach (var sub in subs)
        {
            tasks.Add(Task.Run(async () =>
            {
                await gate.WaitAsync();
                try
                {
                    if (!CanRunStartupNetworkChecks())
                        return;
                    await SubscriptionService.UpdateAsync(sub, deferSave: true);
                    anyUpdated = true;
                }
                catch
                {
                }
                finally
                {
                    gate.Release();
                }
            }));
        }
        await Task.WhenAll(tasks);
        if (anyUpdated)
            SubscriptionService.Save();
    }
}
