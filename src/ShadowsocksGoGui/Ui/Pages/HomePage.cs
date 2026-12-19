using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Models;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Ui.Pages;

/// <summary>Dashboard: selected profile, run/stop, live traffic counters and core log.</summary>
public sealed class HomePage : UserControl, IDisposable
{
    private readonly ComboBox _profileCombo = new() { Width = 280, Classes = { "field" } };
    private readonly TextBlock _status = UiKit.Text("", null, size: 12);
    private readonly Button _start;
    private readonly Button _stop;
    private readonly Border _restartBanner;
    private readonly TextBlock _restartSummary;
    private readonly Button _restartButton;
    private readonly Button _diffButton;
    private readonly StackPanel _overviewHost = new() { Spacing = 8 };
    private readonly StackPanel _trafficHost = new() { Spacing = 8 };
    private readonly ComboBox _serverCombo = new() { MinWidth = 200, Classes = { "field" } };
    private readonly ListBox _logList;
    private readonly TextBox _logFilterBox = new() { Width = 220, Classes = { "field" } };
    private readonly ComboBox _logLevelFilter = new() { Width = 140, Classes = { "field" } };
    private readonly CheckBox _logAutoScroll = new() { Content = Loc.T("home.logAutoScroll"), IsChecked = true };
    private readonly TextBlock _logCountBadge = UiKit.Text("", "caption");
    private readonly ObservableCollection<CoreLogEntry> _visibleLogs = new();
    private readonly List<CoreLogEntry> _allLogs = new();
    private readonly TextBlock _lastUpdate = UiKit.Text("", "caption");
    private readonly TextBlock _apiError = UiKit.Text("", "caption");
    private readonly CheckBox _autoRefresh = new() { Content = Loc.T("home.autoRefresh"), IsChecked = true };
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _logFlushTimer;
    private readonly DispatcherTimer _logFilterDebounce;
    private readonly ConcurrentQueue<string> _pendingLogs = new();
    private const int MaxLogEntries = 2000;

    private bool _updating;
    private bool _switching;
    private bool _starting;
    private bool _stopping;
    private bool _restarting;
    private bool _statsBusy;
    private bool _disposed;
    private int _pausedNewCount;
    private CancellationTokenSource? _statsCts;

    public HomePage()
    {
        _start = UiKit.Button("home.start", () => _ = StartAsync(), "primary");
        _stop = UiKit.Button("home.stop", () => _ = StopAsync(), "ghost");
        _stop.IsEnabled = false;
        _profileCombo.PlaceholderText = Loc.T("ui.selectProfile");

        _restartButton = UiKit.Button("ui.restartCore", () => _ = RestartCoreAsync(), "primary");
        _diffButton = UiKit.Button("ui.viewChanges", () => _ = ShowConfigDiffAsync(), "ghost");
        var restartGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var restartText = UiKit.Text(Loc.T("ui.restartNeeded"), null, size: 12.5, wrap: true);
        restartText.FontWeight = FontWeight.SemiBold;
        restartText.Foreground = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#FCD34D") : Color.Parse("#92400E"));
        _restartSummary = UiKit.Text("", "caption", wrap: true);
        _restartSummary.Foreground = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#FDE68A") : Color.Parse("#78350F"));
        _restartSummary.IsVisible = false;
        var restartInfo = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        restartInfo.Children.Add(restartText);
        restartInfo.Children.Add(_restartSummary);
        var restartActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        restartActions.Children.Add(_diffButton);
        restartActions.Children.Add(_restartButton);
        Grid.SetColumn(restartInfo, 0);
        Grid.SetColumn(restartActions, 1);
        restartGrid.Children.Add(restartInfo);
        restartGrid.Children.Add(restartActions);
        _restartBanner = new Border
        {
            Child = restartGrid,
            Padding = new Thickness(14, 10),
            Margin = new Thickness(0, 0, 0, 12),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#3B2F12") : Color.Parse("#FEF3C7")),
            BorderBrush = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#B45309") : Color.Parse("#F59E0B")),
            BorderThickness = new Thickness(1),
            IsVisible = false,
        };

        var monoFont = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace");
        var errBrush = new SolidColorBrush(Color.Parse(UiKit.IsDark ? "#F87171" : "#DC2626"));
        var warnBrush = new SolidColorBrush(Color.Parse(UiKit.IsDark ? "#FBBF24" : "#D97706"));
        var guiBrush = new SolidColorBrush(Color.Parse(UiKit.IsDark ? "#60A5FA" : "#2563EB"));
        var infoBrush = new SolidColorBrush(UiKit.TextColor);
        _logList = new ListBox
        {
            ItemsSource = _visibleLogs,
            Height = 260,
            Background = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#12151B") : Color.Parse("#F9FAFB")),
            BorderBrush = new SolidColorBrush(UiKit.BorderColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4),
            ItemTemplate = new FuncDataTemplate<CoreLogEntry>((entry, _) =>
            {
                var brush = entry?.Severity switch
                {
                    CoreLogSeverity.Error => errBrush,
                    CoreLogSeverity.Warn => warnBrush,
                    CoreLogSeverity.Gui => guiBrush,
                    _ => infoBrush,
                };
                return new SelectableTextBlock
                {
                    Text = entry?.Text ?? "",
                    FontFamily = monoFont,
                    FontSize = 11.5,
                    Foreground = brush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 1),
                };
            }),
        };

        _logFilterBox.PlaceholderText = Loc.T("home.logFilterPlaceholder");
        _logLevelFilter.Items.Add(new ComboBoxItem { Content = Loc.T("home.logLevelAll"), Tag = CoreLogFilterMode.All });
        _logLevelFilter.Items.Add(new ComboBoxItem { Content = Loc.T("home.logLevelWarn"), Tag = CoreLogFilterMode.WarnAndError });
        _logLevelFilter.Items.Add(new ComboBoxItem { Content = Loc.T("home.logLevelError"), Tag = CoreLogFilterMode.ErrorOnly });
        _logLevelFilter.SelectedIndex = 0;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(AppHost.Settings.StatsRefreshSeconds, 1, 300)) };
        _timer.Tick += (_, _) =>
        {
            if (!_disposed && _autoRefresh.IsChecked == true)
                _ = RefreshStatsAsync(clear: false);
        };
        _autoRefresh.IsCheckedChanged += (_, _) =>
        {
            if (_disposed)
                return;
            if (_autoRefresh.IsChecked == true && AppHost.Core.IsRunning)
                _timer.Start();
            else
                _timer.Stop();
        };

        _logFlushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _logFlushTimer.Tick += (_, _) => FlushPendingLogs();

        _logFilterDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _logFilterDebounce.Tick += (_, _) =>
        {
            _logFilterDebounce.Stop();
            if (!_disposed)
                RebuildVisibleLogs();
        };
        _logFilterBox.TextChanged += (_, _) =>
        {
            _logFilterDebounce.Stop();
            _logFilterDebounce.Start();
        };
        _logLevelFilter.SelectionChanged += (_, _) =>
        {
            if (!_disposed)
                RebuildVisibleLogs();
        };
        _logAutoScroll.IsCheckedChanged += (_, _) =>
        {
            if (_disposed)
                return;
            if (_logAutoScroll.IsChecked == true)
            {
                _pausedNewCount = 0;
                RebuildVisibleLogs();
            }
            else
            {
                UpdateLogCountBadge();
            }
        };

        _profileCombo.SelectionChanged += async (_, _) =>
        {
            if (_updating || _switching || _starting)
                return;
            var name = _profileCombo.SelectedItem as string;
            if (name is null || name == AppHost.CurrentProfileName)
                return;
            await SwitchProfileAsync(name);
        };

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,*") };
        var profileLabel = UiKit.Key("home.profile", "fieldLabel");
        profileLabel.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(profileLabel, 0);
        Grid.SetColumn(_profileCombo, 1);
        _start.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(_start, 2);
        _stop.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(_stop, 3);
        var statusHost = new StackPanel { Spacing = 2, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        statusHost.Children.Add(_status);
        Grid.SetColumn(statusHost, 4);
        top.Children.Add(profileLabel);
        top.Children.Add(_profileCombo);
        top.Children.Add(_start);
        top.Children.Add(_stop);
        top.Children.Add(statusHost);

        var overviewCard = UiKit.Card(UiKit.Stack(0,
            UiKit.Key("home.overview", "sectionTitle"),
            _overviewHost));

        var trafficHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var trafficTitle = UiKit.Key("home.traffic", "sectionTitle");
        var refresh = UiKit.Button("home.refreshNow", () => _ = RefreshStatsAsync(clear: false, force: true), "link");
        Grid.SetColumn(trafficTitle, 0);
        Grid.SetColumn(refresh, 1);
        trafficHeader.Children.Add(trafficTitle);
        trafficHeader.Children.Add(refresh);

        var trafficCard = UiKit.Card(UiKit.Stack(8,
            trafficHeader,
            UiKit.Key("home.trafficHint", "caption"),
            _serverCombo,
            _apiError,
            _trafficHost,
            UiKit.Row(12, _autoRefresh, UiKit.Button("home.reset", () => _ = RefreshStatsAsync(clear: true, force: true), "ghost"), _lastUpdate)));

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        Grid.SetColumn(overviewCard, 0);
        Grid.SetColumn(trafficCard, 1);
        overviewCard.Margin = new Thickness(0, 0, 12, 12);
        columns.Children.Add(overviewCard);
        columns.Children.Add(trafficCard);

        var logHeader = new WrapPanel { Orientation = Orientation.Horizontal };
        logHeader.Children.Add(Pad(UiKit.Key("home.logs", "sectionTitle")));
        logHeader.Children.Add(Pad(UiKit.Button("home.clearLogs", () =>
        {
            AppHost.Core.ClearLog();
            while (_pendingLogs.TryDequeue(out _)) { }
            _allLogs.Clear();
            _visibleLogs.Clear();
            _pausedNewCount = 0;
            UpdateLogCountBadge();
        }, "link")));
        logHeader.Children.Add(Pad(UiKit.Button("home.copyLogs", () => _ = CopyLogsAsync(), "link")));
        logHeader.Children.Add(Pad(UiKit.Button("home.openLogs", () => AppHost.OpenInExplorer(AppPaths.LogsDir), "link")));
        logHeader.Children.Add(Pad(UiKit.Button("home.openCoreLogs", () => AppHost.OpenInExplorer(AppPaths.CoreLogsDir), "link")));

        var logTools = new WrapPanel { Orientation = Orientation.Horizontal };
        logTools.Children.Add(Pad(_logFilterBox));
        logTools.Children.Add(Pad(_logLevelFilter));
        logTools.Children.Add(Pad(_logAutoScroll));
        _logCountBadge.VerticalAlignment = VerticalAlignment.Center;
        logTools.Children.Add(Pad(_logCountBadge));

        var logCard = UiKit.Card(UiKit.Stack(8, logHeader, logTools, _logList));

        var root = new StackPanel { Spacing = 0 };
        root.Children.Add(UiKit.PageHeader("home.title", "home.subtitle"));
        root.Children.Add(UiKit.Card(top));
        root.Children.Add(_restartBanner);
        root.Children.Add(columns);
        root.Children.Add(logCard);
        Content = new ScrollViewer
        {
            Content = root,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0),
        };

        _serverCombo.SelectionChanged += (_, _) =>
        {
            if (!_updating && !_disposed)
                _ = RefreshStatsAsync(clear: false, force: true);
        };

        AppHost.ProfileChanged += OnProfileChanged;
        AppHost.ProfilesChanged += OnProfilesChanged;
        AppHost.RestartNeededChanged += OnRestartNeededChanged;
        AppHost.Core.StateChanged += OnCoreStateChanged;
        AppHost.Core.LogLine += OnLogLine;

        foreach (var line in AppHost.Core.LogSnapshot())
            _allLogs.Add(new CoreLogEntry(line, CoreLogFilter.Classify(line)));
        if (_allLogs.Count > MaxLogEntries)
            _allLogs.RemoveRange(0, _allLogs.Count - MaxLogEntries);
        RebuildVisibleLogs();
        BuildProfileCombo();
        BuildOverview();
        UpdateRunState();
        BuildTraffic();
    }

    private Window? Window => TopLevel.GetTopLevel(this) as Window;

    // -----------------------------------------------------------------------
    // Profiles
    // -----------------------------------------------------------------------

    private void OnProfilesChanged(object? sender, EventArgs e) => BuildProfileCombo();

    private void OnProfileChanged(object? sender, EventArgs e)
    {
        BuildProfileCombo();
        BuildOverview();
        BuildTraffic();
        UpdateRunState();
    }

    private void BuildProfileCombo()
    {
        _updating = true;
        var names = AppHost.Profiles().Where(p => !p.IsBroken).Select(p => p.Name).ToList();
        _profileCombo.ItemsSource = names;
        _profileCombo.SelectedItem = AppHost.CurrentProfileName;
        _updating = false;
    }

    private void BuildOverview()
    {
        _overviewHost.Children.Clear();
        var cfg = AppHost.CurrentConfig;
        if (cfg is null || AppHost.CurrentProfileName is null)
        {
            _overviewHost.Children.Add(UiKit.Empty(AppHost.Profiles().Count == 0 ? "profiles.noProfiles" : "ui.noProfiles"));
            return;
        }

        var grid = new WrapPanel();
        grid.Children.Add(UiKit.KV(Loc.T("home.profile"), AppHost.CurrentProfileName));
        grid.Children.Add(UiKit.KV(Loc.T("home.serversCount"), cfg.Servers.Count.ToString()));
        grid.Children.Add(UiKit.KV(Loc.T("home.clientsCount"), (cfg.Clients.Count + cfg.ClientGroups.Count).ToString()));
        grid.Children.Add(UiKit.KV(Loc.T("home.routesCount"), cfg.Router.Routes.Count.ToString()));
        grid.Children.Add(UiKit.KV(Loc.T("home.apiListeners"), cfg.Api.Listeners.Count.ToString()));
        _overviewHost.Children.Add(grid);

        var issues = ConfigValidator.Validate(cfg, AppHost.CoreDirectory);
        var errors = issues.Count(i => i.Severity == IssueSeverity.Error);
        if (errors == 0)
        {
            _overviewHost.Children.Add(UiKit.Badge(Loc.T("v.ok"), "#16A34A"));
        }
        else
        {
            _overviewHost.Children.Add(UiKit.Badge(Loc.F("home.profileNeedsAttention", errors), "#DC2626"));
            foreach (var issue in issues.Where(i => i.Severity == IssueSeverity.Error).Take(3))
            {
                var line = UiKit.Text("• " + issue.Message, "caption", wrap: true);
                line.Foreground = new SolidColorBrush(Color.Parse("#DC2626"));
                _overviewHost.Children.Add(line);
            }
        }

        var path = ProfileStore.PathFor(AppHost.CurrentProfileName);
        var pathLine = UiKit.Text(path, "caption", wrap: true);
        pathLine.Cursor = UiKit.HandCursor;
        pathLine.PointerPressed += (_, _) => AppHost.OpenInExplorer(path);
        _overviewHost.Children.Add(pathLine);

        var corePath = CoreService.LocateExecutable(AppHost.Settings);
        if (corePath.Length == 0)
        {
            var missing = UiKit.Text(Loc.T("home.coreNotFound") + " — " + Loc.T("home.coreHint"), "caption", wrap: true);
            missing.Foreground = new SolidColorBrush(Color.Parse("#D97706"));
            _overviewHost.Children.Add(missing);
        }

        var actions = new WrapPanel();
        actions.Children.Add(Pad(UiKit.Button("home.openConfig", () => OpenConfig(), "link")));
        actions.Children.Add(Pad(UiKit.Button("home.checkConfig", () => _ = TestConfigAsync(), "link")));
        _overviewHost.Children.Add(actions);
    }

    private static Control Pad(Control c)
    {
        c.Margin = new Thickness(0, 0, 8, 4);
        return c;
    }

    // -----------------------------------------------------------------------
    // Run state
    // -----------------------------------------------------------------------

    private void OnRestartNeededChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed)
                UpdateRunState();
        });

    private void OnCoreStateChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed)
                UpdateRunState();
        });

    private void UpdateRunState()
    {
        if (_disposed)
            return;
        var running = AppHost.Core.IsRunning;
        var busy = _switching || _starting || _stopping || _restarting;
        _start.IsEnabled = !busy && !running && AppHost.CurrentProfileName is { Length: > 0 };
        _stop.IsEnabled = !busy && running;
        _profileCombo.IsEnabled = !busy;
        var showRestart = running && AppHost.ActiveProfileModifiedWhileRunning;
        _restartBanner.IsVisible = showRestart;
        if (showRestart)
        {
            var summary = ConfigDiff.FormatSummary(
                AppHost.RunningConfigDiffs,
                (count, list) => Loc.F("ui.diffSummary", count, list),
                extra => Loc.F("ui.diffMore", extra));
            _restartSummary.Text = summary;
            _restartSummary.IsVisible = summary.Length > 0;
        }
        _diffButton.IsVisible = AppHost.RunningConfigDiffs.Count > 0;
        _restartButton.IsEnabled = !busy;
        if (_switching)
        {
            _status.Text = Loc.T("ui.switchingProfile");
            _status.Foreground = new SolidColorBrush(Color.Parse("#6B7280"));
        }
        else if (_restarting)
        {
            _status.Text = Loc.T("ui.restarting");
            _status.Foreground = new SolidColorBrush(Color.Parse("#6B7280"));
        }
        else if (_starting)
        {
            _status.Text = Loc.T("ui.starting");
            _status.Foreground = new SolidColorBrush(Color.Parse("#6B7280"));
        }
        else if (_stopping)
        {
            _status.Text = Loc.T("ui.stopping");
            _status.Foreground = new SolidColorBrush(Color.Parse("#6B7280"));
        }
        else
        {
            _status.Text = running
                ? $"{Loc.T("ui.running")} · {Loc.T("home.pid")} {AppHost.Core.ProcessId}"
                : Loc.T("ui.notRunning");
            _status.Foreground = new SolidColorBrush(Color.Parse(running ? "#16A34A" : "#6B7280"));
        }
        if (running && _autoRefresh.IsChecked == true)
        {
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    private void SetStatus(string message, bool error = false)
    {
        _status.Text = message;
        _status.Foreground = new SolidColorBrush(Color.Parse(error ? "#DC2626" : "#6B7280"));
    }

    private async Task ShowConfigDiffAsync()
    {
        var owner = Window;
        if (owner is null)
            return;
        var shouldRestart = await Dialogs.ConfigDiffAsync(owner, AppHost.RunningConfigDiffs, offerRestart: true);
        if (shouldRestart && !_disposed)
            await RestartCoreAsync();
    }

    private async Task SwitchProfileAsync(string name)
    {
        if (_switching)
            return;

        _switching = true;
        UpdateRunState();
        CoreStartOutcome? startOutcome = null;
        try
        {
            var result = await ProfileSwitcher.SwitchAsync(name, Window, message => SetStatus(message));
            if (result.WasRunning)
                startOutcome = result.Start;
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, true);
        }
        finally
        {
            _switching = false;
            UpdateRunState();
            if (startOutcome is { Cancelled: true })
                SetStatus(Loc.T("ui.notRunning"));
            else if (startOutcome is { Started: false, Error: { Length: > 0 } error })
                SetStatus(error, true);
            _ = RefreshStatsAsync(clear: false);
        }
    }

    private async Task StartAsync()
    {
        if (_starting || _switching)
            return;

        _starting = true;
        UpdateRunState();
        CoreStartOutcome? outcome = null;
        try
        {
            outcome = await ProfileSwitcher.StartCurrentAsync(Window, message => SetStatus(message));
        }
        catch (Exception ex)
        {
            outcome = new CoreStartOutcome(false, Error: ex.Message);
        }
        finally
        {
            _starting = false;
            UpdateRunState();
            if (outcome is { Cancelled: true })
                SetStatus(Loc.T("ui.notRunning"));
            else if (outcome is { Started: false, Error: { Length: > 0 } error })
                SetStatus(error, true);
            if (outcome is { Started: true })
                _ = RefreshStatsAsync(clear: false);
        }
    }

    private async Task RestartCoreAsync()
    {
        if (_restarting || _switching || _starting || _stopping)
            return;
        _restarting = true;
        UpdateRunState();
        CoreStartOutcome? outcome = null;
        try
        {
            outcome = await ProfileSwitcher.RestartCurrentAsync(Window, message => SetStatus(message));
        }
        catch (Exception ex)
        {
            outcome = new CoreStartOutcome(false, Error: ex.Message);
        }
        finally
        {
            _restarting = false;
            if (!_disposed)
            {
                UpdateRunState();
                if (outcome is { Cancelled: true })
                    SetStatus(Loc.T("ui.notRunning"));
                else if (outcome is { Started: false, Error: { Length: > 0 } error })
                    SetStatus(error, true);
                if (outcome is { Started: true })
                    _ = RefreshStatsAsync(clear: false, force: true);
            }
        }
    }

    private async Task StopAsync()
    {
        if (_stopping || _switching || _starting)
            return;
        _stopping = true;
        UpdateRunState();
        try
        {
            await ProfileSwitcher.StopCurrentAsync();
        }
        catch (Exception ex)
        {
            if (!_disposed)
                SetStatus(ex.Message, true);
        }
        finally
        {
            _stopping = false;
            if (!_disposed)
                UpdateRunState();
        }
    }

    private void OpenConfig()
    {
        if (AppHost.CurrentProfileName is null)
            return;
        var path = ProfileStore.PathFor(AppHost.CurrentProfileName);
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", $"\"{path}\"");
            else
                Process.Start("xdg-open", $"\"{path}\"");
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
        }
    }

    private async Task TestConfigAsync()
    {
        var name = AppHost.CurrentProfileName;
        if (name is null)
            return;
        var owner = Window;
        try
        {
            AppHost.SaveCurrent();
            var core = CoreService.LocateExecutable(AppHost.Settings);
            if (core.Length == 0)
            {
                if (!_disposed)
                    _status.Text = Loc.T("home.coreNotFound");
                return;
            }
            var result = await AppHost.Core.TestConfigAsync(core, ProfileStore.PathFor(name));
            if (!_disposed && owner is not null)
            {
                await Dialogs.InfoAsync(owner, Loc.T("home.checkConfig"),
                    result.Ok ? Loc.T("v.ok") : result.Output,
                    result.Ok ? null : Loc.T("ui.error"));
            }
        }
        catch (Exception ex)
        {
            Diag.Exception("HomePage.TestConfig", ex);
            if (!_disposed)
                SetStatus(ex.Message, true);
        }
    }

    // -----------------------------------------------------------------------
    // Traffic
    // -----------------------------------------------------------------------

    private void BuildTraffic()
    {
        _trafficHost.Children.Clear();
        _apiError.Text = "";
        _lastUpdate.Text = "";
        var cfg = AppHost.CurrentConfig;
        _updating = true;
        var names = cfg?.Servers.Select(s => s.Name).ToList() ?? new List<string>();
        _serverCombo.ItemsSource = names;
        _serverCombo.SelectedItem = DefaultServerName(cfg, names);
        _updating = false;

        if (cfg is null)
            return;
        if (StatsApiClient.GetBaseUrl(cfg.Api) is null)
        {
            var hint = UiKit.Text(Loc.T("home.noApiHint"), "caption", wrap: true);
            hint.Foreground = new SolidColorBrush(Color.Parse("#D97706"));
            _trafficHost.Children.Add(hint);
            return;
        }
        _trafficHost.Children.Add(UiKit.Text(Loc.T("ui.loading"), "caption"));
        _ = LoadServerNamesAsync();
        _ = RefreshStatsAsync(clear: false, force: true);
    }

    private async Task LoadServerNamesAsync()
    {
        var cfg = AppHost.CurrentConfig;
        if (_disposed || cfg is null || StatsApiClient.GetBaseUrl(cfg.Api) is null)
            return;
        var result = await StatsApiClient.GetServerNamesAsync(cfg.Api);
        if (_disposed || !ReferenceEquals(cfg, AppHost.CurrentConfig) || !result.Ok || result.Value is null)
            return;
        var names = result.Value;
        if (names.Count == 0)
            names = cfg.Servers.Select(s => s.Name).ToList();
        var current = _serverCombo.SelectedItem as string;
        _updating = true;
        _serverCombo.ItemsSource = names;
        _serverCombo.SelectedItem = current is not null && names.Contains(current) ? current : DefaultServerName(cfg, names);
        _updating = false;
    }

    private static string? DefaultServerName(ConfigFile? cfg, IReadOnlyList<string> names)
    {
        var httpName = cfg?.Servers
            .FirstOrDefault(s => string.Equals(s.Protocol, Protocols.Http, StringComparison.OrdinalIgnoreCase))?.Name;
        if (httpName is null)
        {
            var namedHttp = names.FirstOrDefault(n => string.Equals(n, "http", StringComparison.OrdinalIgnoreCase));
            if (namedHttp is not null)
                return namedHttp;
        }
        else
        {
            var match = names.FirstOrDefault(n => string.Equals(n, httpName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return match;
        }
        return names.FirstOrDefault();
    }

    private async Task RefreshStatsAsync(bool clear, bool force = false)
    {
        var cfg = AppHost.CurrentConfig;
        if (_disposed || cfg is null || StatsApiClient.GetBaseUrl(cfg.Api) is null)
            return;
        if (_statsBusy && !force && !clear)
            return;

        var server = _serverCombo.SelectedItem as string;
        if (string.IsNullOrEmpty(server))
            server = cfg.Servers.FirstOrDefault()?.Name;
        if (string.IsNullOrEmpty(server))
            return;

        var prev = _statsCts;
        if (prev is not null)
        {
            try { prev.Cancel(); } catch { }
            prev.Dispose();
        }
        var cts = new CancellationTokenSource();
        _statsCts = cts;
        _statsBusy = true;
        try
        {
            var result = await StatsApiClient.GetServerStatsAsync(cfg.Api, server, clear, cts.Token);
            if (_disposed || cts.IsCancellationRequested || !ReferenceEquals(cfg, AppHost.CurrentConfig))
                return;
            if (!result.Ok || result.Value is null)
            {
                _trafficHost.Children.Clear();
                _apiError.Text = Loc.F("home.apiError", result.Error);
                _apiError.Foreground = new SolidColorBrush(Color.Parse("#DC2626"));
                return;
            }
            _apiError.Text = "";
            RenderStats(result.Value);
            _lastUpdate.Text = Loc.F("home.lastUpdate") + " " + DateTime.Now.ToString("HH:mm:ss");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_disposed && !cts.IsCancellationRequested && ReferenceEquals(cfg, AppHost.CurrentConfig))
            {
                _trafficHost.Children.Clear();
                _apiError.Text = Loc.F("home.apiError", ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_statsCts, cts))
                _statsBusy = false;
        }
    }

    private void RenderStats(ServerStats stats)
    {
        _trafficHost.Children.Clear();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        AddStat(grid, 0, "home.downlink", StatsApiClient.FormatBytes(stats.DownlinkBytes), Color.Parse("#2563EB"));
        AddStat(grid, 1, "home.uplink", StatsApiClient.FormatBytes(stats.UplinkBytes), Color.Parse("#16A34A"));
        AddStat(grid, 2, "home.totalTraffic", StatsApiClient.FormatBytes(stats.TotalBytes), UiKit.TextColor);
        _trafficHost.Children.Add(grid);
        var details = new WrapPanel();
        details.Children.Add(UiKit.KV(Loc.T("home.downPackets"), stats.DownlinkPackets.ToString()));
        details.Children.Add(UiKit.KV(Loc.T("home.upPackets"), stats.UplinkPackets.ToString()));
        details.Children.Add(UiKit.KV(Loc.T("home.tcpSessions"), stats.TcpSessions.ToString()));
        details.Children.Add(UiKit.KV(Loc.T("home.udpSessions"), stats.UdpSessions.ToString()));
        details.Children.Add(UiKit.KV(Loc.T("home.downBytes"), stats.DownlinkBytes.ToString() + " " + Loc.T("ui.bytesUnit")));
        details.Children.Add(UiKit.KV(Loc.T("home.upBytes"), stats.UplinkBytes.ToString() + " " + Loc.T("ui.bytesUnit")));
        _trafficHost.Children.Add(details);

        if (stats.Users.Count > 0)
        {
            _trafficHost.Children.Add(UiKit.Separator());
            _trafficHost.Children.Add(UiKit.Key("home.users", "fieldLabel"));
            var rows = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
            rows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            rows.Children.Add(HeaderCell(Loc.T("subs.nodeName"), 0));
            rows.Children.Add(HeaderCell(Loc.T("home.uplink"), 1));
            rows.Children.Add(HeaderCell(Loc.T("home.downlink"), 2));
            var rowIndex = 1;
            foreach (var user in stats.Users.OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase))
            {
                rows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var name = UiKit.Text(user.Username, null, size: 12);
                Grid.SetRow(name, rowIndex);
                Grid.SetColumn(name, 0);
                var up = UiKit.Text(StatsApiClient.FormatBytes(user.UplinkBytes), null, size: 12, wrap: false);
                Grid.SetRow(up, rowIndex);
                Grid.SetColumn(up, 1);
                var down = UiKit.Text(StatsApiClient.FormatBytes(user.DownlinkBytes), null, size: 12, wrap: false);
                Grid.SetRow(down, rowIndex);
                Grid.SetColumn(down, 2);
                rows.Children.Add(name);
                rows.Children.Add(up);
                rows.Children.Add(down);
                rowIndex++;
            }
            _trafficHost.Children.Add(rows);
        }
        else
        {
            _trafficHost.Children.Add(UiKit.Caption(Loc.T("home.noUsers")));
        }
    }

    private static void AddStat(Grid grid, int column, string labelKey, string value, Color color)
    {
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 10, 6) };
        panel.Children.Add(UiKit.Key(labelKey, "caption"));
        var tb = UiKit.Text(value, null, size: 20);
        tb.FontWeight = FontWeight.SemiBold;
        tb.Foreground = new SolidColorBrush(color);
        panel.Children.Add(tb);
        Grid.SetColumn(panel, column);
        grid.Children.Add(panel);
    }

    private static Control HeaderCell(string text, int column)
    {
        var tb = UiKit.Text(text, "caption");
        Grid.SetColumn(tb, column);
        Grid.SetRow(tb, 0);
        return tb;
    }

    // -----------------------------------------------------------------------
    // Log
    // -----------------------------------------------------------------------

    private CoreLogFilterMode CurrentLogFilterMode =>
        _logLevelFilter.SelectedItem is ComboBoxItem { Tag: CoreLogFilterMode mode } ? mode : CoreLogFilterMode.All;

    private async Task CopyLogsAsync()
    {
        var owner = Window;
        if (owner is null)
            return;
        if (!await Dialogs.ConfirmAsync(owner, Loc.T("home.copyLogsTitle"),
                Loc.T("home.copyLogsBody"), "ui.copy"))
            return;
        if (_disposed)
            return;

        var text = string.Join("\n", _visibleLogs.Select(e => PrivacyText.RedactLogLine(e.Text)));
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
    }

    private void OnLogLine(object? sender, string line)
    {
        if (_disposed)
            return;
        _pendingLogs.Enqueue(line);
        if (!_logFlushTimer.IsEnabled)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed && !_logFlushTimer.IsEnabled)
                    _logFlushTimer.Start();
            });
        }
    }

    private void FlushPendingLogs()
    {
        _logFlushTimer.Stop();
        if (_disposed || _pendingLogs.IsEmpty)
            return;

        var mode = CurrentLogFilterMode;
        var query = _logFilterBox.Text;
        var autoScroll = _logAutoScroll.IsChecked == true;
        var addedVisible = false;

        while (_pendingLogs.TryDequeue(out var line))
        {
            var entry = new CoreLogEntry(line, CoreLogFilter.Classify(line));
            _allLogs.Add(entry);
            if (_allLogs.Count > MaxLogEntries)
                _allLogs.RemoveAt(0);

            if (autoScroll)
            {
                if (CoreLogFilter.Matches(entry, mode, query))
                {
                    _visibleLogs.Add(entry);
                    if (_visibleLogs.Count > MaxLogEntries)
                        _visibleLogs.RemoveAt(0);
                    addedVisible = true;
                }
            }
            else
            {
                _pausedNewCount++;
            }
        }

        if (addedVisible && autoScroll && _visibleLogs.Count > 0)
            _logList.ScrollIntoView(_visibleLogs[^1]);
        UpdateLogCountBadge();
    }

    private void RebuildVisibleLogs()
    {
        var mode = CurrentLogFilterMode;
        var query = _logFilterBox.Text;
        _visibleLogs.Clear();
        foreach (var entry in _allLogs)
        {
            if (CoreLogFilter.Matches(entry, mode, query))
                _visibleLogs.Add(entry);
        }
        if (_logAutoScroll.IsChecked == true && _visibleLogs.Count > 0)
            _logList.ScrollIntoView(_visibleLogs[^1]);
        UpdateLogCountBadge();
    }

    private void UpdateLogCountBadge()
    {
        if (_logAutoScroll.IsChecked != true && _pausedNewCount > 0)
        {
            _logCountBadge.Text = Loc.F("home.logPausedBadge", _pausedNewCount);
            _logCountBadge.Foreground = new SolidColorBrush(Color.Parse("#D97706"));
            return;
        }
        _logCountBadge.ClearValue(TextBlock.ForegroundProperty);
        var isFiltered = CurrentLogFilterMode != CoreLogFilterMode.All || !string.IsNullOrWhiteSpace(_logFilterBox.Text);
        _logCountBadge.Text = isFiltered
            ? Loc.F("home.logMatchCount", _visibleLogs.Count, _allLogs.Count)
            : "";
    }

    // -----------------------------------------------------------------------
    // Lifetime
    // -----------------------------------------------------------------------

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _logFlushTimer.Stop();
        _logFilterDebounce.Stop();
        if (_statsCts is { } cts)
        {
            _statsCts = null;
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
        AppHost.ProfileChanged -= OnProfileChanged;
        AppHost.ProfilesChanged -= OnProfilesChanged;
        AppHost.RestartNeededChanged -= OnRestartNeededChanged;
        AppHost.Core.StateChanged -= OnCoreStateChanged;
        AppHost.Core.LogLine -= OnLogLine;
    }
}
