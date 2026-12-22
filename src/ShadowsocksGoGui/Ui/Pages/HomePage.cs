using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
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
    private readonly Button _quickRestart;
    private readonly Button _copyLogsButton;
    private readonly Border _restartBanner;
    private readonly TextBlock _restartSummary;
    private readonly Button _restartButton;
    private readonly Button _diffButton;
    private readonly StackPanel _overviewHost = new() { Spacing = 8 };
    private readonly StackPanel _trafficHost = new() { Spacing = 8 };
    private readonly ComboBox _serverCombo = new() { MinWidth = 200, Classes = { "field" } };
    private readonly ListBox _logList;
    private readonly Border _logHintBanner;
    private readonly TextBlock _logHintTitle;
    private readonly TextBlock _logHintDetail;
    private readonly TextBox _logFilterBox = new() { Width = 220, Classes = { "field" } };
    private readonly ComboBox _logLevelFilter = new() { Width = 140, Classes = { "field" } };
    private readonly CheckBox _logAutoScroll = new() { Content = Loc.T("home.logAutoScroll"), IsChecked = true };
    private readonly TextBlock _logCountBadge = UiKit.Text("", "caption");
    private readonly ObservableCollection<CoreLogEntry> _visibleLogs = [];
    private readonly Queue<CoreLogEntry> _allLogs = new(MaxLogEntries + 16);
    private readonly Dictionary<string, int> _hintCounts = new(StringComparer.Ordinal);
    private CoreLogHintMatch? _activeBannerHint;
    private string? _dismissedHintId;
    private readonly TextBlock _lastUpdate = UiKit.Text("", "caption");
    private readonly TextBlock _apiError = UiKit.Text("", "caption");
    private readonly CheckBox _autoRefresh = new() { Content = Loc.T("home.autoRefresh"), IsChecked = true };
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _logFlushTimer;
    private readonly DispatcherTimer _logFilterDebounce;
    private readonly ConcurrentQueue<string> _pendingLogs = new();
    private const int MaxLogEntries = 2000;

    private int _logFlushScheduled;
    private bool _isActive = true;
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
        _quickRestart = UiKit.Button("ui.restart", () => _ = RestartCoreAsync(), "ghost");
        _quickRestart.IsEnabled = false;
        _profileCombo.PlaceholderText = Loc.T("ui.selectProfile");

        _restartButton = UiKit.Button("ui.restartCore", () => _ = RestartCoreAsync(), "primary");
        _diffButton = UiKit.Button("ui.viewChanges", () => _ = ShowConfigDiffAsync(), "ghost");
        var restartGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var restartText = UiKit.Text(Loc.T("ui.restartNeeded"), null, size: 12.5, wrap: true);
        restartText.FontWeight = FontWeight.SemiBold;
        restartText.Foreground = UiKit.WarnBannerTitleBrush;
        _restartSummary = UiKit.Text("", "caption", wrap: true);
        _restartSummary.Foreground = UiKit.WarnBannerDetailBrush;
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
            Background = UiKit.WarnBannerBgBrush,
            BorderBrush = UiKit.WarnBannerBorderBrush,
            BorderThickness = new Thickness(1),
            IsVisible = false,
        };

        var monoFont = UiKit.MonoFont;
        var errBrush = UiKit.DangerBrush;
        var warnBrush = UiKit.WarningBrush;
        var guiBrush = UiKit.GuiLogBrush;
        var infoBrush = UiKit.TextBrush;
        var inlineHintInfoBrush = UiKit.SecondaryBrush;
        var inlineHintWarnBrush = UiKit.WarnBannerTitleBrush;
        var inlineHintErrBrush = UiKit.ErrBannerTitleBrush;

        _logHintTitle = UiKit.Text("", null, size: 12, wrap: true);
        _logHintTitle.FontWeight = FontWeight.SemiBold;
        _logHintDetail = UiKit.Text("", "caption", wrap: true);
        var hintDismiss = new Button { Content = Loc.T("home.logHintDismiss") };
        hintDismiss.Classes.Add("link");
        hintDismiss.VerticalAlignment = VerticalAlignment.Center;
        hintDismiss.Margin = new Thickness(12, 0, 0, 0);
        var hintTextStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        hintTextStack.Children.Add(_logHintTitle);
        hintTextStack.Children.Add(_logHintDetail);
        var hintGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(hintTextStack, 0);
        Grid.SetColumn(hintDismiss, 1);
        hintGrid.Children.Add(hintTextStack);
        hintGrid.Children.Add(hintDismiss);
        _logHintBanner = new Border
        {
            Child = hintGrid,
            Padding = new Thickness(12, 8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            IsVisible = false,
        };
        hintDismiss.Click += (_, _) =>
        {
            if (_activeBannerHint is { } active)
                _dismissedHintId = active.Id;
            _logHintBanner.IsVisible = false;
        };

        _logList = new ListBox
        {
            ItemsSource = _visibleLogs,
            Height = 260,
            Background = UiKit.LogBgBrush,
            BorderBrush = UiKit.BorderBrush,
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
                var lineBlock = new SelectableTextBlock
                {
                    Text = entry?.Text ?? "",
                    FontFamily = monoFont,
                    FontSize = 11.5,
                    Foreground = brush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 1),
                };
                if (entry?.Hint is not { } hint)
                    return lineBlock;

                var title = Loc.T(hint.TitleKey);
                var detail = Loc.T(hint.DetailKey);
                var hintBrush = hint.Severity switch
                {
                    CoreLogSeverity.Error => inlineHintErrBrush,
                    CoreLogSeverity.Warn => inlineHintWarnBrush,
                    _ => inlineHintInfoBrush,
                };
                var hintBlock = new TextBlock
                {
                    Text = Loc.F("home.logHintInline", title, detail),
                    FontSize = 11,
                    Foreground = hintBrush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(12, 0, 2, 2),
                };
                var panel = new StackPanel { Spacing = 1 };
                panel.Children.Add(lineBlock);
                panel.Children.Add(hintBlock);
                ToolTip.SetTip(panel, $"{title}\n{detail}");
                return panel;
            }),
        };

        _logFilterBox.PlaceholderText = Loc.T("home.logFilterPlaceholder");
        _logFilterBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(_logFilterBox.Text))
            {
                _logFilterBox.Text = "";
                e.Handled = true;
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F && (e.KeyModifiers & KeyModifiers.Control) != 0)
            {
                _logFilterBox.Focus();
                _logFilterBox.SelectAll();
                e.Handled = true;
            }
        };

        _logLevelFilter.Items.Add(new ComboBoxItem { Content = Loc.T("home.logLevelAll"), Tag = CoreLogFilterMode.All });
        _logLevelFilter.Items.Add(new ComboBoxItem { Content = Loc.T("home.logLevelWarn"), Tag = CoreLogFilterMode.WarnAndError });
        _logLevelFilter.Items.Add(new ComboBoxItem { Content = Loc.T("home.logLevelError"), Tag = CoreLogFilterMode.ErrorOnly });
        _logLevelFilter.SelectedIndex = 0;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(AppHost.Settings.StatsRefreshSeconds, 1, 300)) };
        _timer.Tick += (_, _) =>
        {
            if (!_disposed && _isActive && _autoRefresh.IsChecked == true)
                _ = RefreshStatsAsync(clear: false);
        };
        _autoRefresh.IsCheckedChanged += (_, _) =>
        {
            if (_disposed)
                return;
            SyncStatsTimer();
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

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,Auto,*") };
        var profileLabel = UiKit.Key("home.profile", "fieldLabel");
        profileLabel.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(profileLabel, 0);
        Grid.SetColumn(_profileCombo, 1);
        _start.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(_start, 2);
        _stop.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(_stop, 3);
        _quickRestart.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(_quickRestart, 4);
        var statusHost = new StackPanel { Spacing = 2, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        statusHost.Children.Add(_status);
        Grid.SetColumn(statusHost, 5);
        top.Children.Add(profileLabel);
        top.Children.Add(_profileCombo);
        top.Children.Add(_start);
        top.Children.Add(_stop);
        top.Children.Add(_quickRestart);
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
            ResetLogHintBanner();
            UpdateLogCountBadge();
        }, "link")));
        _copyLogsButton = UiKit.Button("home.copyLogs", () => _ = CopyLogsAsync(), "link");
        logHeader.Children.Add(Pad(_copyLogsButton));
        logHeader.Children.Add(Pad(UiKit.Button("home.openLogs", () => AppHost.OpenInExplorer(AppPaths.LogsDir), "link")));
        logHeader.Children.Add(Pad(UiKit.Button("home.openCoreLogs", () => AppHost.OpenInExplorer(AppPaths.CoreLogsDir), "link")));

        var logTools = new WrapPanel { Orientation = Orientation.Horizontal };
        logTools.Children.Add(Pad(_logFilterBox));
        logTools.Children.Add(Pad(_logLevelFilter));
        logTools.Children.Add(Pad(_logAutoScroll));
        _logCountBadge.VerticalAlignment = VerticalAlignment.Center;
        logTools.Children.Add(Pad(_logCountBadge));

        var logCard = UiKit.Card(UiKit.Stack(8, logHeader, logTools, _logHintBanner, _logList));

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
        {
            var entry = CreateLogEntry(line);
            _allLogs.Enqueue(entry);
            while (_allLogs.Count > MaxLogEntries)
                _allLogs.Dequeue();
            RecordHintForBanner(line, entry.Hint);
        }
        UpdateLogHintBanner();
        RebuildVisibleLogs();
        BuildProfileCombo();
        BuildOverview();
        UpdateRunState();
        BuildTraffic();
    }

    public void SetActive(bool active)
    {
        if (_disposed || _isActive == active)
            return;
        _isActive = active;
        SyncStatsTimer();
        if (active && AppHost.Core.IsRunning)
            _ = RefreshStatsAsync(clear: false);
    }

    private void SyncStatsTimer()
    {
        if (_isActive && AppHost.Core.IsRunning && _autoRefresh.IsChecked == true)
            _timer.Start();
        else
            _timer.Stop();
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
        grid.Children.Add(UiKit.KV(Loc.T("home.serversCount"), cfg.Servers.Count.ToString(CultureInfo.InvariantCulture)));
        grid.Children.Add(UiKit.KV(Loc.T("home.clientsCount"), (cfg.Clients.Count + cfg.ClientGroups.Count).ToString(CultureInfo.InvariantCulture)));
        grid.Children.Add(UiKit.KV(Loc.T("home.routesCount"), cfg.Router.Routes.Count.ToString(CultureInfo.InvariantCulture)));
        grid.Children.Add(UiKit.KV(Loc.T("home.apiListeners"), cfg.Api.Listeners.Count.ToString(CultureInfo.InvariantCulture)));
        _overviewHost.Children.Add(grid);

        var endpoints = CollectLocalProxies(cfg);
        if (endpoints.Count > 0 || SystemProxyService.IsSupported)
        {
            var proxyRow = new WrapPanel { Orientation = Orientation.Horizontal };
            if (endpoints.Count > 0)
            {
                var label = UiKit.Text(Loc.T("home.localProxies") + ":", "caption");
                label.Margin = new Thickness(0, 4, 8, 4);
                proxyRow.Children.Add(label);
                foreach (var (proto, address) in endpoints)
                {
                    var chipLabel = UiKit.Text($"{proto} {address}", "mono", size: 11.5);
                    var chip = new Border { Child = chipLabel, Margin = new Thickness(0, 2, 6, 2), Cursor = UiKit.HandCursor };
                    chip.Classes.Add("chip");
                    UiKit.SetTip(chip, Loc.T("home.clickToCopy"));
                    var capturedAddress = address;
                    var capturedDefault = $"{proto} {address}";
                    chip.PointerPressed += async (_, _) =>
                    {
                        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
                            return;
                        await clipboard.SetTextAsync(capturedAddress);
                        if (_disposed)
                            return;
                        chipLabel.Text = $"{capturedDefault} · {Loc.T("ui.copied")}";
                        await Task.Delay(1200);
                        if (!_disposed)
                            chipLabel.Text = capturedDefault;
                    };
                    proxyRow.Children.Add(chip);
                }
            }
            if (SystemProxyService.IsSupported && AppHost.Settings.SyncSystemProxy)
            {
                var active = SystemProxyService.IsActive;
                var sysBadge = UiKit.Badge(
                    Loc.T(active ? "home.systemProxyOn" : "home.systemProxyOff"),
                    active ? UiKit.SuccessSolidBrush : UiKit.SecondaryBrush);
                sysBadge.Margin = new Thickness(4, 4, 0, 4);
                proxyRow.Children.Add(sysBadge);
            }
            _overviewHost.Children.Add(proxyRow);
        }

        var issues = ConfigValidator.Validate(cfg, AppHost.CoreDirectory);
        var errors = issues.Count(i => i.Severity == IssueSeverity.Error);
        if (errors == 0)
        {
            _overviewHost.Children.Add(UiKit.Badge(Loc.T("v.ok"), UiKit.SuccessSolidBrush));
        }
        else
        {
            _overviewHost.Children.Add(UiKit.Badge(Loc.F("home.profileNeedsAttention", errors), UiKit.DangerSolidBrush));
            foreach (var issue in issues.Where(i => i.Severity == IssueSeverity.Error).Take(3))
            {
                var line = UiKit.Text("• " + issue.Message, "caption", wrap: true);
                line.Foreground = UiKit.DangerSolidBrush;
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
            missing.Foreground = UiKit.WarningSolidBrush;
            _overviewHost.Children.Add(missing);
        }

        var actions = new WrapPanel();
        actions.Children.Add(Pad(UiKit.Button("home.openConfig", () => OpenConfig(), "link")));
        actions.Children.Add(Pad(UiKit.Button("home.checkConfig", () => _ = TestConfigAsync(), "link")));
        _overviewHost.Children.Add(actions);
    }

    private static List<(string Proto, string Address)> CollectLocalProxies(ConfigFile cfg)
    {
        var list = new List<(string, string)>(4);
        foreach (var s in cfg.Servers)
        {
            var proto = s.Protocol switch
            {
                var p when Protocols.IsSocks5(p) => "SOCKS5",
                var p when Protocols.IsHttp(p) => "HTTP",
                _ => null,
            };
            if (proto is null)
                continue;

            var added = false;
            foreach (var tcp in s.TcpListeners)
            {
                if (TryFormatDisplayAddress(tcp.Address, out var addr))
                {
                    list.Add((proto, addr));
                    added = true;
                }
            }
            if (!added && s.EnableTcp && TryFormatDisplayAddress(s.Listen, out var legacyAddr))
                list.Add((proto, legacyAddr));
        }
        return list;
    }

    private static bool TryFormatDisplayAddress(string? raw, out string formatted)
    {
        formatted = "";
        if (string.IsNullOrWhiteSpace(raw))
            return false;
        HostPort.Split(raw, out var host, out var port);
        if (port.IsEmpty)
            return false;
        if (HostPort.IsWildcardHost(host))
            host = "127.0.0.1";
        formatted = host.Contains(':') && host[0] != '['
            ? $"[{host}]:{port}"
            : $"{host}:{port}";
        return true;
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
            if (_disposed)
                return;
            UpdateRunState();
            BuildOverview();
        });

    private void UpdateRunState()
    {
        if (_disposed)
            return;
        var running = AppHost.Core.IsRunning;
        var busy = _switching || _starting || _stopping || _restarting;
        _start.IsEnabled = !busy && !running && AppHost.CurrentProfileName is { Length: > 0 };
        _stop.IsEnabled = !busy && running;
        _quickRestart.IsEnabled = !busy && running;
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
            _status.Foreground = UiKit.SecondaryBrush;
        }
        else if (_restarting)
        {
            _status.Text = Loc.T("ui.restarting");
            _status.Foreground = UiKit.SecondaryBrush;
        }
        else if (_starting)
        {
            _status.Text = Loc.T("ui.starting");
            _status.Foreground = UiKit.SecondaryBrush;
        }
        else if (_stopping)
        {
            _status.Text = Loc.T("ui.stopping");
            _status.Foreground = UiKit.SecondaryBrush;
        }
        else
        {
            _status.Text = running
                ? $"{Loc.T("ui.running")} · {Loc.T("home.pid")} {AppHost.Core.ProcessId}"
                : Loc.T("ui.notRunning");
            _status.Foreground = running ? UiKit.SuccessSolidBrush : UiKit.SecondaryBrush;
        }
        SyncStatsTimer();
    }

    private void SetStatus(string message, bool error = false)
    {
        _status.Text = message;
        _status.Foreground = error ? UiKit.DangerSolidBrush : UiKit.SecondaryBrush;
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
        if (!AppHost.TryOpenTextFile(path, out var error) && error.Length > 0)
            SetStatus(error, true);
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
            hint.Foreground = UiKit.WarningSolidBrush;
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
                _apiError.Foreground = UiKit.DangerSolidBrush;
                return;
            }
            _apiError.Text = "";
            RenderStats(result.Value);
            _lastUpdate.Text = Loc.T("home.lastUpdate") + " " + DateTime.Now.ToString("HH:mm:ss");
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
        AddStat(grid, 0, "home.downlink", StatsApiClient.FormatBytes(stats.DownlinkBytes), UiKit.AccentBrush);
        AddStat(grid, 1, "home.uplink", StatsApiClient.FormatBytes(stats.UplinkBytes), UiKit.SuccessSolidBrush);
        AddStat(grid, 2, "home.totalTraffic", StatsApiClient.FormatBytes(stats.TotalBytes), UiKit.TextBrush);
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

    private static void AddStat(Grid grid, int column, string labelKey, string value, IBrush foreground)
    {
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 10, 6) };
        panel.Children.Add(UiKit.Key(labelKey, "caption"));
        var tb = UiKit.Text(value, null, size: 20);
        tb.FontWeight = FontWeight.SemiBold;
        tb.Foreground = foreground;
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
        {
            await clipboard.SetTextAsync(text);
            if (_disposed)
                return;
            _copyLogsButton.Content = Loc.T("ui.copied");
            await Task.Delay(1500);
            if (!_disposed)
                _copyLogsButton.Content = Loc.T("home.copyLogs");
        }
    }

    private void OnLogLine(object? sender, string line)
    {
        if (_disposed)
            return;
        _pendingLogs.Enqueue(line);
        if (Interlocked.CompareExchange(ref _logFlushScheduled, 1, 0) == 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed)
                    return;
                if (!_logFlushTimer.IsEnabled)
                    _logFlushTimer.Start();
            });
        }
    }

    private void FlushPendingLogs()
    {
        _logFlushTimer.Stop();
        Interlocked.Exchange(ref _logFlushScheduled, 0);
        if (_disposed)
            return;
        if (_pendingLogs.IsEmpty)
            return;

        var mode = CurrentLogFilterMode;
        var query = _logFilterBox.Text;
        var autoScroll = _logAutoScroll.IsChecked == true;
        List<CoreLogEntry>? batchVisible = autoScroll ? new List<CoreLogEntry>() : null;

        while (_pendingLogs.TryDequeue(out var line))
        {
            var entry = CreateLogEntry(line);
            _allLogs.Enqueue(entry);
            while (_allLogs.Count > MaxLogEntries)
                _allLogs.Dequeue();
            RecordHintForBanner(line, entry.Hint);

            if (batchVisible is not null)
            {
                if (CoreLogFilter.Matches(entry, mode, query))
                    batchVisible.Add(entry);
            }
            else
            {
                _pausedNewCount++;
            }
        }

        if (batchVisible is { Count: > 0 })
        {
            if (batchVisible.Count >= MaxLogEntries)
            {
                _visibleLogs.Clear();
                for (var i = batchVisible.Count - MaxLogEntries; i < batchVisible.Count; i++)
                    _visibleLogs.Add(batchVisible[i]);
            }
            else
            {
                var overflow = _visibleLogs.Count + batchVisible.Count - MaxLogEntries;
                if (overflow > 0)
                {
                    // Avoid repeated O(N) shifts when a burst exceeds the ring buffer.
                    if (overflow > 64)
                    {
                        RebuildVisibleLogs();
                    }
                    else
                    {
                        for (var i = 0; i < overflow; i++)
                            _visibleLogs.RemoveAt(0);
                        foreach (var entry in batchVisible)
                            _visibleLogs.Add(entry);
                    }
                }
                else
                {
                    foreach (var entry in batchVisible)
                        _visibleLogs.Add(entry);
                }
            }
            if (_visibleLogs.Count > 0)
                _logList.ScrollIntoView(_visibleLogs[^1]);
        }

        UpdateLogHintBanner();
        UpdateLogCountBadge();

        // If new lines arrived between TryDequeue returning false and Interlocked.Exchange, schedule another pass.
        if (!_pendingLogs.IsEmpty && Interlocked.CompareExchange(ref _logFlushScheduled, 1, 0) == 0)
            _logFlushTimer.Start();
    }

    private static CoreLogEntry CreateLogEntry(string line) =>
        new(line, CoreLogFilter.Classify(line), CoreLogHint.Match(line));

    private void RecordHintForBanner(string line, CoreLogHintMatch? hint)
    {
        if (line.Contains("[gui] started ", StringComparison.OrdinalIgnoreCase))
        {
            ResetLogHintBanner();
            return;
        }

        if (hint is not { SurfaceInBanner: true })
            return;

        _hintCounts[hint.Id] = _hintCounts.TryGetValue(hint.Id, out var count) ? count + 1 : 1;
        _activeBannerHint = hint;
        if (_dismissedHintId is not null && !string.Equals(_dismissedHintId, hint.Id, StringComparison.Ordinal))
            _dismissedHintId = null;
    }

    private void ResetLogHintBanner()
    {
        _hintCounts.Clear();
        _activeBannerHint = null;
        _dismissedHintId = null;
        _logHintBanner.IsVisible = false;
    }

    private void UpdateLogHintBanner()
    {
        if (_activeBannerHint is not { } hint || string.Equals(_dismissedHintId, hint.Id, StringComparison.Ordinal))
        {
            _logHintBanner.IsVisible = false;
            return;
        }

        var isError = hint.Severity == CoreLogSeverity.Error;
        _logHintBanner.Background = isError ? UiKit.ErrBannerBgBrush : UiKit.WarnBannerBgBrush;
        _logHintBanner.BorderBrush = isError ? UiKit.ErrBannerBorderBrush : UiKit.WarnBannerBorderBrush;
        _logHintTitle.Foreground = isError ? UiKit.ErrBannerTitleBrush : UiKit.WarnBannerTitleBrush;
        _logHintDetail.Foreground = isError ? UiKit.ErrBannerDetailBrush : UiKit.WarnBannerDetailBrush;

        var title = Loc.T(hint.TitleKey);
        var count = _hintCounts.TryGetValue(hint.Id, out var c) ? c : 1;
        _logHintTitle.Text = count > 1 ? Loc.F("home.logHintCount", title, count) : title;
        _logHintDetail.Text = Loc.T(hint.DetailKey);
        _logHintBanner.IsVisible = true;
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
            _logCountBadge.Foreground = UiKit.WarningSolidBrush;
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
