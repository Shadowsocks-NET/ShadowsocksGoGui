using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    private readonly StackPanel _overviewHost = new() { Spacing = 8 };
    private readonly StackPanel _trafficHost = new() { Spacing = 8 };
    private readonly ComboBox _serverCombo = new() { MinWidth = 200, Classes = { "field" } };
    private readonly TextBox _log = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"),
        FontSize = 11.5,
        Height = 230,
    };
    private readonly TextBlock _lastUpdate = UiKit.Text("", "caption");
    private readonly TextBlock _apiError = UiKit.Text("", "caption");
    private readonly CheckBox _autoRefresh = new() { Content = Loc.T("home.autoRefresh"), IsChecked = true };
    private readonly DispatcherTimer _timer;

    private bool _updating;
    private bool _switching;
    private bool _starting;
    private bool _statsBusy;
    private CancellationTokenSource? _statsCts;

    public HomePage()
    {
        _start = UiKit.Button("home.start", () => _ = StartAsync(), "primary");
        _stop = UiKit.Button("home.stop", () => _ = StopAsync(), "ghost");
        _stop.IsEnabled = false;
        _profileCombo.PlaceholderText = Loc.T("ui.selectProfile");

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(AppHost.Settings.StatsRefreshSeconds, 1, 300)) };
        _timer.Tick += (_, _) => _ = RefreshStatsAsync(clear: false);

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
        var refresh = UiKit.Button("home.refreshNow", () => _ = RefreshStatsAsync(clear: false), "link");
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
            UiKit.Row(12, _autoRefresh, UiKit.Button("home.reset", () => _ = RefreshStatsAsync(clear: true), "ghost"), _lastUpdate)));

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        Grid.SetColumn(overviewCard, 0);
        Grid.SetColumn(trafficCard, 1);
        overviewCard.Margin = new Thickness(0, 0, 12, 12);
        columns.Children.Add(overviewCard);
        columns.Children.Add(trafficCard);

        var logHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        logHeader.Children.Add(UiKit.Key("home.logs", "sectionTitle"));
        logHeader.Children.Add(UiKit.Button("home.clearLogs", () =>
        {
            AppHost.Core.ClearLog();
            _log.Text = "";
        }, "link"));
        logHeader.Children.Add(UiKit.Button("home.copyLogs", () => _ = CopyLogsAsync(), "link"));
        logHeader.Children.Add(UiKit.Button("home.openLogs", () => AppHost.OpenInExplorer(AppPaths.LogsDir), "link"));
        logHeader.Children.Add(UiKit.Button("home.openCoreLogs", () => AppHost.OpenInExplorer(AppPaths.CoreLogsDir), "link"));

        var logCard = UiKit.Card(UiKit.Stack(8, logHeader, _log));

        var root = new StackPanel { Spacing = 0 };
        root.Children.Add(UiKit.PageHeader("home.title", "home.subtitle"));
        root.Children.Add(UiKit.Card(top));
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
            if (!_updating)
                _ = RefreshStatsAsync(clear: false);
        };

        AppHost.ProfileChanged += OnProfileChanged;
        AppHost.ProfilesChanged += OnProfilesChanged;
        AppHost.Core.StateChanged += OnCoreStateChanged;
        AppHost.Core.LogLine += OnLogLine;

        _log.Text = string.Join("\n", AppHost.Core.LogSnapshot());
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
        pathLine.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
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

    private void OnCoreStateChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(UpdateRunState);

    private void UpdateRunState()
    {
        var running = AppHost.Core.IsRunning;
        var busy = _switching || _starting;
        _start.IsEnabled = !busy && !running && AppHost.CurrentProfileName is { Length: > 0 };
        _stop.IsEnabled = !busy && running;
        _profileCombo.IsEnabled = !busy;
        if (_switching)
        {
            _status.Text = Loc.T("ui.switchingProfile");
            _status.Foreground = new SolidColorBrush(Color.Parse("#6B7280"));
        }
        else if (_starting)
        {
            _status.Text = Loc.T("ui.starting");
            _status.Foreground = new SolidColorBrush(Color.Parse("#6B7280"));
        }
        else
        {
            _status.Text = running
                ? $"{Loc.T("ui.running")} · {Loc.T("home.pid")} {AppHost.Core.ProcessId}"
                : Loc.T("ui.notRunning");
            _status.Foreground = new SolidColorBrush(Color.Parse(running ? "#16A34A" : "#6B7280"));
        }
        if (running)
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

    private async Task StopAsync()
    {
        _status.Text = Loc.T("ui.stopping");
        await AppHost.Core.StopAsync();
        UpdateRunState();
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
        if (AppHost.CurrentProfileName is null)
            return;
        AppHost.SaveCurrent();
        var core = CoreService.LocateExecutable(AppHost.Settings);
        if (core.Length == 0)
        {
            _status.Text = Loc.T("home.coreNotFound");
            return;
        }
        var result = await AppHost.Core.TestConfigAsync(core, ProfileStore.PathFor(AppHost.CurrentProfileName));
        if (Window is not null)
        {
            await Dialogs.InfoAsync(Window, Loc.T("home.checkConfig"),
                result.Ok ? Loc.T("v.ok") : result.Output,
                result.Ok ? null : Loc.T("ui.error"));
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
        _ = RefreshStatsAsync(clear: false);
    }

    private async Task LoadServerNamesAsync()
    {
        if (AppHost.CurrentConfig is null || StatsApiClient.GetBaseUrl(AppHost.CurrentConfig.Api) is null)
            return;
        var result = await StatsApiClient.GetServerNamesAsync(AppHost.CurrentConfig.Api);
        if (!result.Ok || result.Value is null || AppHost.CurrentConfig is null)
            return;
        var names = result.Value;
        if (names.Count == 0)
            names = AppHost.CurrentConfig.Servers.Select(s => s.Name).ToList();
        var current = _serverCombo.SelectedItem as string;
        _updating = true;
        _serverCombo.ItemsSource = names;
        _serverCombo.SelectedItem = current is not null && names.Contains(current) ? current : DefaultServerName(AppHost.CurrentConfig, names);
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

    private async Task RefreshStatsAsync(bool clear)
    {
        var cfg = AppHost.CurrentConfig;
        if (cfg is null || StatsApiClient.GetBaseUrl(cfg.Api) is null || _statsBusy)
            return;

        var server = _serverCombo.SelectedItem as string;
        if (string.IsNullOrEmpty(server))
            server = cfg.Servers.FirstOrDefault()?.Name;
        if (string.IsNullOrEmpty(server))
            return;

        _statsBusy = true;
        _statsCts?.Cancel();
        _statsCts = new CancellationTokenSource();
        try
        {
            var result = await StatsApiClient.GetServerStatsAsync(cfg.Api, server, clear, _statsCts.Token);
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
            _trafficHost.Children.Clear();
            _apiError.Text = Loc.F("home.apiError", ex.Message);
        }
        finally
        {
            _statsBusy = false;
        }
    }

    private void RenderStats(ServerStats stats)
    {
        _trafficHost.Children.Clear();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        AddStat(grid, 0, "home.downlink", StatsApiClient.FormatBytes(stats.DownlinkBytes), "#2563EB");
        AddStat(grid, 1, "home.uplink", StatsApiClient.FormatBytes(stats.UplinkBytes), "#16A34A");
        AddStat(grid, 2, "home.totalTraffic", StatsApiClient.FormatBytes(stats.TotalBytes), "#111827");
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

    private static void AddStat(Grid grid, int column, string labelKey, string value, string color)
    {
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 10, 6) };
        panel.Children.Add(UiKit.Key(labelKey, "caption"));
        var tb = UiKit.Text(value, null, size: 20);
        tb.FontWeight = FontWeight.SemiBold;
        tb.Foreground = new SolidColorBrush(Color.Parse(color));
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

    private async Task CopyLogsAsync()
    {
        if (Window is null)
            return;
        if (!await Dialogs.ConfirmAsync(Window, Loc.T("home.copyLogsTitle"),
                Loc.T("home.copyLogsBody"), "ui.copy"))
            return;

        var text = PrivacyText.RedactLogLine(_log.Text ?? "");
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
    }

    private void OnLogLine(object? sender, string line)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var text = _log.Text ?? "";
            if (text.Length > 0)
                text += "\n";
            text += line;
            if (text.Length > 200_000)
                text = text[^200_000..];
            _log.Text = text;
            _log.CaretIndex = text.Length;
        });
    }

    // -----------------------------------------------------------------------
    // Lifetime
    // -----------------------------------------------------------------------

    public void Dispose()
    {
        _timer.Stop();
        _statsCts?.Cancel();
        AppHost.ProfileChanged -= OnProfileChanged;
        AppHost.ProfilesChanged -= OnProfilesChanged;
        AppHost.Core.StateChanged -= OnCoreStateChanged;
        AppHost.Core.LogLine -= OnLogLine;
    }
}
