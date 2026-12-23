using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Services;
using ShadowsocksGoGui.Ui;

namespace ShadowsocksGoGui.Ui.Pages;

/// <summary>GUI-only preferences: core location and updates, language, theme, data folders.</summary>
public sealed class SettingsPage : UserControl, IDisposable
{
    private readonly TextBox _corePath = new() { Classes = { "field" } };
    private readonly TextBlock _versionText = UiKit.Text("", "caption", wrap: true);
    private readonly TextBlock _updateText = UiKit.Text("", "caption", wrap: true);
    private readonly Button _download;
    private readonly TextBlock _appVersionText = UiKit.Text("", "caption", wrap: true);
    private readonly TextBlock _appUpdateText = UiKit.Text("", "caption", wrap: true);
    private readonly Button _appCheck;
    private readonly Button _appInstall;
    private readonly ComboBox _appChannel = new() { Classes = { "field" }, MinWidth = 220 };
    private readonly ComboBox _language = new() { Classes = { "field" } };
    private readonly ComboBox _theme = new() { Classes = { "field" } };
    private readonly ComboBox _seasonal = new() { Classes = { "field" } };
    private readonly ComboBox _logLevel = new() { Classes = { "field" } };
    private readonly ComboBox _refresh = new() { Classes = { "field" } };
    private readonly CheckBox _inlineHelp = new() { Classes = { "field" }, Content = "" };
    private readonly CheckBox _confirmDelete = new() { Classes = { "field" }, Content = "" };
    private readonly CheckBox _autoCheck = new() { Classes = { "field" }, Content = "" };
    private readonly CheckBox _autoDownload = new() { Classes = { "field" }, Content = "" };
    private readonly CheckBox _checkSubs = new() { Classes = { "field" }, Content = "" };
    private readonly CheckBox _autoRestartOnCrash = new() { Classes = { "field" }, Content = "" };
    private readonly CheckBox _coreLogToFile = new() { Classes = { "field" }, Content = "" };
    private readonly ComboBox _coreLogRetention = new() { Classes = { "field" } };
    private readonly CheckBox _trayEnabled = new() { Classes = { "field" }, Content = "" };
    private readonly CheckBox _closeToTray = new() { Classes = { "field" }, Content = "" };
    private readonly CheckBox _startMinimized = new() { Classes = { "field" }, Content = "" };
    private readonly CheckBox _autoStart = new() { Classes = { "field" }, Content = "" };
    private readonly CheckBox _autoConnect = new() { Classes = { "field" }, Content = "" };
    private readonly CheckBox _syncProxy = new() { Classes = { "field" }, Content = "" };
    private readonly TextBox _proxyBypass = new() { Classes = { "field" } };
    private readonly Button _resetProxy;
    private readonly ComboBox _startupMode = new() { Classes = { "field" } };
    private readonly ComboBox _startupProfile = new() { Classes = { "field" } };
    private readonly CancellationTokenSource _appUpdateCts = new();
    private readonly Avalonia.Threading.DispatcherTimer _versionDebounce;
    private readonly Avalonia.Threading.DispatcherTimer _proxyBypassDebounce;
    private CancellationTokenSource? _versionCts;
    private CoreRelease? _release;
    private AppUpdateRelease? _appRelease;
    private bool _loading = true;
    private bool _loadingStartupProfile;
    private bool _coreUpdateBusy;
    private bool _appUpdateBusy;
    private bool _disposed;

    public SettingsPage()
    {
        _versionDebounce = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _versionDebounce.Tick += (_, _) =>
        {
            _versionDebounce.Stop();
            if (!_disposed)
                _ = RefreshVersionAsync();
        };
        _proxyBypassDebounce = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _proxyBypassDebounce.Tick += (_, _) =>
        {
            _proxyBypassDebounce.Stop();
            if (!_disposed && AppHost.Settings.SyncSystemProxy && AppHost.Core.IsRunning && AppHost.CurrentConfig is { } cfg)
                SystemProxyService.Enable(SystemProxyService.ResolveEndpoint(cfg), AppHost.Settings.SystemProxyBypass);
        };
        _resetProxy = UiKit.Button("settings.resetProxy", () => _ = ResetSystemProxyAsync(), "ghost");
        _proxyBypass.PlaceholderText = Loc.T("settings.proxyBypassPlaceholder");
        _download = UiKit.Button("settings.downloadCore", () => _ = DownloadCoreAsync(), "ghost");
        _download.IsEnabled = false;
        _appCheck = UiKit.Button("settings.checkAppUpdate", () => _ = CheckAppUpdateAsync(), "ghost");
        _appInstall = UiKit.Button("settings.installAppUpdate", () => _ = InstallAppUpdateAsync(), "primary");
        _appInstall.IsEnabled = false;

        var coreCard = BuildCoreCard();
        var appUpdateCard = BuildAppUpdateCard();
        var startupCard = BuildStartupCard();
        var appearance = BuildAppearanceCard();
        var runtime = BuildRuntimeCard();
        var data = BuildDataCard();
        var about = BuildAboutCard();

        var middle = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        Grid.SetColumn(appearance, 0);
        Grid.SetColumn(runtime, 1);
        appearance.Margin = new Thickness(0, 0, 12, 12);
        middle.Children.Add(appearance);
        middle.Children.Add(runtime);

        var lower = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        Grid.SetColumn(data, 0);
        Grid.SetColumn(about, 1);
        data.Margin = new Thickness(0, 0, 12, 12);
        lower.Children.Add(data);
        lower.Children.Add(about);

        var root = new StackPanel { Spacing = 0 };
        root.Children.Add(UiKit.PageHeader("settings.title", "settings.subtitle"));
        root.Children.Add(coreCard);
        root.Children.Add(appUpdateCard);
        root.Children.Add(startupCard);
        root.Children.Add(middle);
        root.Children.Add(lower);
        Content = new ScrollViewer
        {
            Content = root,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0),
        };

        LoadSettings();
        _loading = false;
        AppHost.ProfilesChanged += OnProfilesChanged;
        _ = RefreshVersionAsync();
        RefreshAppVersion();
    }


    private Window? Window => TopLevel.GetTopLevel(this) as Window;

    private void LoadSettings()
    {
        var s = AppHost.Settings;
        _corePath.Text = s.CorePath;
        _autoCheck.IsChecked = s.AutoCheckCoreUpdates;
        _autoDownload.IsChecked = s.AutoDownloadCoreUpdates;

        _appChannel.Items.Clear();
        foreach (var ch in AppUpdateService.Channels)
            _appChannel.Items.Add(new ComboBoxItem { Content = Loc.T("choice.updateChannel." + ch), Tag = ch });
        SelectByTag(_appChannel, s.UpdateChannel == AppUpdateService.ChannelBeta ? AppUpdateService.ChannelBeta : AppUpdateService.ChannelStable);
        _inlineHelp.IsChecked = s.ShowInlineHelp;
        _confirmDelete.IsChecked = s.ConfirmDestructiveActions;
        _checkSubs.IsChecked = s.CheckSubscriptionUpdatesOnStartup;
        _autoRestartOnCrash.IsChecked = s.AutoRestartCoreOnCrash;
        _coreLogToFile.IsChecked = s.CoreLogToFile;
        _trayEnabled.IsEnabled = OperatingSystem.IsWindows();
        _trayEnabled.IsChecked = s.EnableTrayIcon && OperatingSystem.IsWindows();
        _closeToTray.IsChecked = _trayEnabled.IsChecked == true && s.CloseToTray;
        _startMinimized.IsChecked = _trayEnabled.IsChecked == true && s.StartMinimized;
        _closeToTray.IsEnabled = _trayEnabled.IsChecked == true;
        _startMinimized.IsEnabled = _trayEnabled.IsChecked == true;
        _autoStart.IsEnabled = StartupService.IsSupported;
        _autoStart.IsChecked = StartupService.IsSupported && StartupService.IsEnabled;
        _autoConnect.IsChecked = s.AutoConnectOnStartup;
        _syncProxy.IsEnabled = SystemProxyService.IsSupported;
        _syncProxy.IsChecked = SystemProxyService.IsSupported && s.SyncSystemProxy;
        _proxyBypass.Text = s.SystemProxyBypass;
        _proxyBypass.IsEnabled = SystemProxyService.IsSupported && _syncProxy.IsChecked == true;
        _resetProxy.IsEnabled = SystemProxyService.IsSupported;

        _startupMode.Items.Clear();
        _startupMode.Items.Add(new ComboBoxItem { Content = Loc.T("settings.startupLast"), Tag = "last" });
        _startupMode.Items.Add(new ComboBoxItem { Content = Loc.T("settings.startupFixed"), Tag = "fixed" });
        SelectByTag(_startupMode, s.StartupProfileMode);
        _startupProfile.IsEnabled = s.StartupProfileMode == "fixed";
        RefreshStartupProfiles();

        _language.Items.Clear();
        foreach (var lang in Loc.Languages)
            _language.Items.Add(new ComboBoxItem { Content = Loc.LanguageName(lang), Tag = lang });
        SelectByTag(_language, s.Language);

        _theme.Items.Clear();
        foreach (var key in new[] { "system", "light", "dark" })
            _theme.Items.Add(new ComboBoxItem { Content = Loc.T("choice.theme." + key), Tag = key });
        SelectByTag(_theme, s.Theme);

        _seasonal.Items.Clear();
        foreach (var mode in SeasonalTheme.Modes)
            _seasonal.Items.Add(new ComboBoxItem { Content = Loc.T("choice.seasonal." + mode), Tag = mode });
        SelectByTag(_seasonal, string.IsNullOrWhiteSpace(s.SeasonalEasterEgg) ? SeasonalTheme.ModeAuto : s.SeasonalEasterEgg);

        _logLevel.Items.Clear();
        foreach (var level in new[] { "debug", "info", "warn", "error" })
            _logLevel.Items.Add(level);
        _logLevel.SelectedItem = s.LogLevel;

        _refresh.Items.Clear();
        foreach (var seconds in new[] { 2, 3, 5, 10, 15, 30, 60 })
            _refresh.Items.Add(new ComboBoxItem { Content = $"{seconds} {Loc.T("ui.seconds")}", Tag = seconds });
        SelectByTag(_refresh, s.StatsRefreshSeconds);

        _coreLogRetention.Items.Clear();
        foreach (var (days, labelKey) in new[]
                 {
                     (7, "settings.coreLogDays7"),
                     (14, "settings.coreLogDays14"),
                     (30, "settings.coreLogDays30"),
                     (90, "settings.coreLogDays90"),
                     (0, "settings.coreLogKeepAll"),
                 })
            _coreLogRetention.Items.Add(new ComboBoxItem { Content = Loc.T(labelKey), Tag = days });
        SelectByTag(_coreLogRetention, s.CoreLogRetentionDays);
        _coreLogRetention.IsEnabled = s.CoreLogToFile;
    }

    private static void SelectByTag(ComboBox combo, object tag)
    {
        for (var i = 0; i < combo.ItemCount; i++)
        {
            if (combo.Items[i] is ComboBoxItem item && Equals(item.Tag, tag))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
    }

    private Control BuildCoreCard()
    {
        var browse = UiKit.Button("ui.browse", () => _ = BrowseCoreAsync(), "ghost");
        var detect = UiKit.Button("settings.autoDetect", () => _ = DetectAsync(), "ghost");
        var pathRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        Grid.SetColumn(_corePath, 0);
        Grid.SetColumn(browse, 1);
        Grid.SetColumn(detect, 2);
        browse.Margin = new Thickness(6, 0, 0, 0);
        detect.Margin = new Thickness(6, 0, 0, 0);
        pathRow.Children.Add(_corePath);
        pathRow.Children.Add(browse);
        pathRow.Children.Add(detect);

        _corePath.TextChanged += (_, _) =>
        {
            if (_loading)
                return;
            AppHost.Settings.CorePath = _corePath.Text ?? "";
            _versionDebounce.Stop();
            _versionDebounce.Start();
        };

        _autoCheck.IsCheckedChanged += (_, _) =>
        {
            if (!_loading)
                AppHost.Settings.AutoCheckCoreUpdates = _autoCheck.IsChecked == true;
        };
        _autoDownload.IsCheckedChanged += (_, _) =>
        {
            if (!_loading)
                AppHost.Settings.AutoDownloadCoreUpdates = _autoDownload.IsChecked == true;
        };

        var checks = new StackPanel { Spacing = 2 };
        checks.Children.Add(Line(Loc.T("settings.autoCheck"), _autoCheck));
        checks.Children.Add(Line(Loc.T("settings.autoDownload"), _autoDownload));

        var updateRow = new WrapPanel();
        updateRow.Children.Add(Pad(UiKit.Button("settings.checkNow", () => _ = CheckUpdateAsync(), "ghost")));
        updateRow.Children.Add(Pad(_download));

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(UiKit.SectionHeader("settings.core", "settings.corePathHint"));
        body.Children.Add(UiKit.Text(Loc.T("settings.corePath"), "fieldLabel"));
        body.Children.Add(pathRow);
        body.Children.Add(_versionText);
        body.Children.Add(checks);
        body.Children.Add(updateRow);
        body.Children.Add(_updateText);
        body.Children.Add(UiKit.Caption(Loc.T("settings.coreSource")));

        return UiKit.Card(body);
    }

    private Control BuildAppUpdateCard()
    {
        _appChannel.SelectionChanged += (_, _) =>
        {
            if (_loading || _appChannel.SelectedItem is not ComboBoxItem item || item.Tag is not string channel)
                return;
            AppHost.Settings.UpdateChannel = channel;
            _appRelease = null;
            _appInstall.IsEnabled = false;
            RefreshAppVersion();
        };

        var buttons = new WrapPanel();
        buttons.Children.Add(Pad(_appCheck));
        buttons.Children.Add(Pad(_appInstall));

        var info = new StackPanel { Spacing = 3 };
        info.Children.Add(_appVersionText);
        info.Children.Add(_appUpdateText);

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(info, 0);
        Grid.SetColumn(buttons, 1);
        top.Children.Add(info);
        top.Children.Add(buttons);

        var channelRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var channelLabel = UiKit.Text(Loc.T("settings.updateChannel"), "fieldLabel");
        channelLabel.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(channelLabel, 0);
        Grid.SetColumn(_appChannel, 1);
        channelRow.Children.Add(channelLabel);
        channelRow.Children.Add(_appChannel);

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(UiKit.SectionHeader("settings.appUpdate", "settings.appUpdateHint"));
        body.Children.Add(channelRow);
        body.Children.Add(UiKit.Caption(Loc.T("settings.updateChannelHint")));
        body.Children.Add(top);
        body.Children.Add(UiKit.Separator());
        body.Children.Add(UiKit.Link(Loc.T("settings.openReleases"), () => AppHost.OpenHttpsUrl(AppUpdateService.ReleasesPageUrl)));
        return UiKit.Card(body);
    }

    private Control BuildStartupCard()
    {
        _trayEnabled.IsCheckedChanged += (_, _) =>
        {
            if (_loading)
                return;
            var enabled = _trayEnabled.IsChecked == true;
            AppHost.Settings.EnableTrayIcon = enabled;
            if (!enabled)
            {
                AppHost.Settings.CloseToTray = false;
                AppHost.Settings.StartMinimized = false;
            }

            _loading = true;
            _closeToTray.IsChecked = enabled && AppHost.Settings.CloseToTray;
            _startMinimized.IsChecked = enabled && AppHost.Settings.StartMinimized;
            _loading = false;
            _closeToTray.IsEnabled = enabled;
            _startMinimized.IsEnabled = enabled;

            AppHost.RaiseTraySettingsChanged();
            StartupService.UpdateCommandIfEnabled(AppHost.Settings.StartMinimized);
        };
        _closeToTray.IsCheckedChanged += (_, _) =>
        {
            if (_loading)
                return;
            AppHost.Settings.CloseToTray = _closeToTray.IsChecked == true;
            AppHost.RaiseTraySettingsChanged();
        };
        _startMinimized.IsCheckedChanged += (_, _) =>
        {
            if (_loading)
                return;
            AppHost.Settings.StartMinimized = _startMinimized.IsChecked == true;
            StartupService.UpdateCommandIfEnabled(AppHost.Settings.StartMinimized);
        };
        _autoStart.IsCheckedChanged += (_, _) =>
        {
            if (_loading)
                return;
            var enabled = _autoStart.IsChecked == true;
            if (enabled && !StartupService.IsSupported)
            {
                _loading = true;
                _autoStart.IsChecked = false;
                _loading = false;
                _ = ShowStartupErrorAsync(Loc.T("settings.autoStartUnsupported"));
                return;
            }

            var (ok, error) = StartupService.SetEnabled(enabled, AppHost.Settings.StartMinimized);
            if (!ok)
            {
                _loading = true;
                _autoStart.IsChecked = !enabled;
                _loading = false;
                _ = ShowStartupErrorAsync(error);
                return;
            }
            AppHost.Settings.AutoStartAtLogin = enabled;
        };
        _autoConnect.IsCheckedChanged += (_, _) =>
        {
            if (!_loading)
                AppHost.Settings.AutoConnectOnStartup = _autoConnect.IsChecked == true;
        };
        _syncProxy.IsCheckedChanged += (_, _) =>
        {
            if (_loading)
                return;
            var enabled = _syncProxy.IsChecked == true;
            AppHost.Settings.SyncSystemProxy = enabled;
            _proxyBypass.IsEnabled = SystemProxyService.IsSupported && enabled;
            if (!enabled)
            {
                SystemProxyService.Disable();
                return;
            }
            if (AppHost.Core.IsRunning && AppHost.CurrentConfig is { } cfg)
                SystemProxyService.Enable(SystemProxyService.ResolveEndpoint(cfg), AppHost.Settings.SystemProxyBypass);
        };
        _proxyBypass.TextChanged += (_, _) =>
        {
            if (_loading)
                return;
            AppHost.Settings.SystemProxyBypass = _proxyBypass.Text ?? "";
            _proxyBypassDebounce.Stop();
            _proxyBypassDebounce.Start();
        };
        _startupMode.SelectionChanged += (_, _) =>
        {
            if (_loading || _startupMode.SelectedItem is not ComboBoxItem item || item.Tag is not string mode)
                return;
            AppHost.Settings.StartupProfileMode = mode;
            _startupProfile.IsEnabled = mode == "fixed";
            if (mode == "fixed" && _startupProfile.SelectedItem is string fixedName)
                AppHost.Settings.StartupProfile = fixedName;
        };
        _startupProfile.SelectionChanged += (_, _) =>
        {
            if (_loading || _loadingStartupProfile || AppHost.Settings.StartupProfileMode != "fixed")
                return;
            if (_startupProfile.SelectedItem is string name)
                AppHost.Settings.StartupProfile = name;
        };

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(UiKit.SectionHeader("settings.startup", "settings.startupHint"));
        body.Children.Add(Line(Loc.T("settings.enableTray"), _trayEnabled));
        body.Children.Add(UiKit.Caption(Loc.T("settings.enableTrayHint")));
        body.Children.Add(Line(Loc.T("settings.closeToTray"), _closeToTray));
        body.Children.Add(UiKit.Caption(Loc.T("settings.closeToTrayHint")));
        body.Children.Add(Line(Loc.T("settings.startMinimized"), _startMinimized));
        body.Children.Add(UiKit.Caption(Loc.T("settings.startMinimizedHint")));
        body.Children.Add(UiKit.Separator());
        body.Children.Add(Line(Loc.T("settings.autoStart"), _autoStart));
        body.Children.Add(UiKit.Caption(StartupService.IsSupported
            ? Loc.T("settings.autoStartHint")
            : Loc.T("settings.autoStartUnsupported")));
        body.Children.Add(Line(Loc.T("settings.autoConnect"), _autoConnect));
        body.Children.Add(UiKit.Caption(Loc.T("settings.autoConnectHint")));
        body.Children.Add(Line(Loc.T("settings.syncProxy"), _syncProxy));
        body.Children.Add(UiKit.Caption(SystemProxyService.IsSupported
            ? Loc.T("settings.syncProxyHint")
            : Loc.T("settings.syncProxyUnsupported")));
        body.Children.Add(UiKit.Text(Loc.T("settings.proxyBypass"), "fieldLabel"));
        var bypassRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(_proxyBypass, 0);
        Grid.SetColumn(_resetProxy, 1);
        _resetProxy.Margin = new Thickness(8, 0, 0, 0);
        bypassRow.Children.Add(_proxyBypass);
        bypassRow.Children.Add(_resetProxy);
        body.Children.Add(bypassRow);
        body.Children.Add(UiKit.Caption(Loc.T("settings.proxyBypassHint")));
        body.Children.Add(UiKit.Separator());
        body.Children.Add(UiKit.Text(Loc.T("settings.startupProfile"), "fieldLabel"));
        var profileRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var modeLabel = UiKit.Text(Loc.T("settings.startupMode"), "fieldLabel");
        modeLabel.Margin = new Thickness(0, 0, 8, 4);
        Grid.SetColumn(modeLabel, 0);
        Grid.SetColumn(_startupMode, 1);
        profileRow.Children.Add(modeLabel);
        profileRow.Children.Add(_startupMode);
        body.Children.Add(profileRow);
        var profilePick = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var profileLabel = UiKit.Text(Loc.T("settings.startupProfilePick"), "fieldLabel");
        profileLabel.Margin = new Thickness(0, 0, 8, 4);
        Grid.SetColumn(profileLabel, 0);
        Grid.SetColumn(_startupProfile, 1);
        profilePick.Children.Add(profileLabel);
        profilePick.Children.Add(_startupProfile);
        body.Children.Add(profilePick);
        body.Children.Add(UiKit.Caption(Loc.T("settings.startupProfileHint")));
        return UiKit.Card(body);
    }

    private void RefreshStartupProfiles()
    {
        var names = AppHost.Profiles().Where(p => !p.IsBroken).Select(p => p.Name).ToList();
        var current = AppHost.CurrentProfileName;
        var wanted = AppHost.Settings.StartupProfile;
        if (wanted.Length == 0 || !names.Contains(wanted))
            wanted = current is { Length: > 0 } && names.Contains(current) ? current : names.FirstOrDefault();

        _loadingStartupProfile = true;
        _startupProfile.ItemsSource = names;
        _startupProfile.SelectedItem = wanted;
        _loadingStartupProfile = false;

        if (AppHost.Settings.StartupProfileMode == "fixed" && wanted is not null)
            AppHost.Settings.StartupProfile = wanted;
    }

    private void OnProfilesChanged(object? sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed)
                RefreshStartupProfiles();
        });

    private async Task ShowStartupErrorAsync(string error)
    {
        if (Window is not null)
            await Dialogs.InfoAsync(Window, Loc.T("settings.startup"), error, Loc.T("ui.error"));
    }

    private async Task ResetSystemProxyAsync()
    {
        var owner = Window;
        if (owner is null)
            return;
        if (!await Dialogs.ConfirmAsync(owner, Loc.T("settings.resetProxyConfirmTitle"),
                Loc.T("settings.resetProxyConfirmBody"), "ui.ok"))
            return;
        if (_disposed)
            return;
        var (ok, error) = SystemProxyService.ForceReset();
        await Dialogs.InfoAsync(owner, Loc.T("settings.resetProxyConfirmTitle"),
            ok ? Loc.T("settings.resetProxyDone") : Loc.F("settings.resetProxyFailed", error));
    }

    private static Control Pad(Control c)
    {
        c.Margin = new Thickness(0, 0, 8, 4);
        return c;
    }

    private static Control Line(string label, CheckBox check)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        check.Content = label;
        row.Children.Add(check);
        return row;
    }

    private Control BuildAppearanceCard()
    {
        _language.SelectionChanged += (_, _) =>
        {
            if (_loading || _language.SelectedItem is not ComboBoxItem item || item.Tag is not string lang)
                return;
            AppHost.ApplyLanguage(lang);
        };
        _theme.SelectionChanged += (_, _) =>
        {
            if (_loading || _theme.SelectedItem is not ComboBoxItem item || item.Tag is not string theme)
                return;
            AppHost.Settings.Theme = theme;
            AppHost.ApplyTheme();
            AppHost.RaiseUiSettingsChanged();
        };
        _seasonal.SelectionChanged += (_, _) =>
        {
            if (_loading || _seasonal.SelectedItem is not ComboBoxItem item || item.Tag is not string mode)
                return;
            AppHost.Settings.SeasonalEasterEgg = mode;
            AppHost.RaiseSeasonalSettingsChanged();
        };
        _inlineHelp.IsCheckedChanged += (_, _) =>
        {
            if (_loading)
                return;
            AppHost.Settings.ShowInlineHelp = _inlineHelp.IsChecked == true;
            AppHost.RaiseUiSettingsChanged();
        };

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(UiKit.SectionHeader("settings.appearance"));
        body.Children.Add(UiKit.Text(Loc.T("settings.language"), "fieldLabel"));
        body.Children.Add(_language);
        body.Children.Add(UiKit.Caption(Loc.T("settings.languageHint")));
        body.Children.Add(UiKit.Text(Loc.T("settings.theme"), "fieldLabel"));
        body.Children.Add(_theme);
        body.Children.Add(UiKit.Text(Loc.T("settings.seasonal"), "fieldLabel"));
        body.Children.Add(_seasonal);
        body.Children.Add(UiKit.Caption(Loc.T("settings.seasonalHint")));
        body.Children.Add(Line(Loc.T("settings.inlineHelp"), _inlineHelp));
        body.Children.Add(UiKit.Caption(Loc.T("settings.inlineHelpHint")));
        return UiKit.Card(body);
    }

    private Control BuildRuntimeCard()
    {
        _logLevel.SelectionChanged += (_, _) =>
        {
            if (_loading || _logLevel.SelectedItem is not string level)
                return;
            AppHost.Settings.LogLevel = level;
        };
        _refresh.SelectionChanged += (_, _) =>
        {
            if (_loading || _refresh.SelectedItem is not ComboBoxItem item || item.Tag is not int seconds)
                return;
            AppHost.Settings.StatsRefreshSeconds = seconds;
        };
        _confirmDelete.IsCheckedChanged += (_, _) =>
        {
            if (!_loading)
                AppHost.Settings.ConfirmDestructiveActions = _confirmDelete.IsChecked == true;
        };
        _checkSubs.IsCheckedChanged += (_, _) =>
        {
            if (!_loading)
                AppHost.Settings.CheckSubscriptionUpdatesOnStartup = _checkSubs.IsChecked == true;
        };
        _autoRestartOnCrash.IsCheckedChanged += (_, _) =>
        {
            if (!_loading)
                AppHost.Settings.AutoRestartCoreOnCrash = _autoRestartOnCrash.IsChecked == true;
        };
        _coreLogToFile.IsCheckedChanged += (_, _) =>
        {
            if (_loading)
                return;
            AppHost.Settings.CoreLogToFile = _coreLogToFile.IsChecked == true;
            _coreLogRetention.IsEnabled = AppHost.Settings.CoreLogToFile;
            AppHost.Core.ConfigureFileLogging(AppHost.Settings.CoreLogToFile, AppHost.Settings.CoreLogRetentionDays);
        };
        _coreLogRetention.SelectionChanged += (_, _) =>
        {
            if (_loading || _coreLogRetention.SelectedItem is not ComboBoxItem item || item.Tag is not int days)
                return;
            AppHost.Settings.CoreLogRetentionDays = days;
            AppHost.Core.ConfigureFileLogging(AppHost.Settings.CoreLogToFile, AppHost.Settings.CoreLogRetentionDays);
        };

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(UiKit.SectionHeader("settings.runtime"));
        body.Children.Add(UiKit.Text(Loc.T("settings.logLevel"), "fieldLabel"));
        body.Children.Add(_logLevel);
        body.Children.Add(UiKit.Caption(Loc.T("settings.logLevelHint")));
        body.Children.Add(Line(Loc.T("settings.coreLogToFile"), _coreLogToFile));
        body.Children.Add(UiKit.Caption(Loc.T("settings.coreLogToFileHint")));
        body.Children.Add(UiKit.Text(Loc.T("settings.coreLogRetention"), "fieldLabel"));
        body.Children.Add(_coreLogRetention);
        body.Children.Add(UiKit.Text(Loc.T("settings.statsRefresh"), "fieldLabel"));
        body.Children.Add(_refresh);
        body.Children.Add(Line(Loc.T("settings.confirmDelete"), _confirmDelete));
        body.Children.Add(UiKit.Caption(Loc.T("settings.confirmDeleteHint")));
        body.Children.Add(Line(Loc.T("settings.autoRestartOnCrash"), _autoRestartOnCrash));
        body.Children.Add(UiKit.Caption(Loc.T("settings.autoRestartOnCrashHint")));
        body.Children.Add(Line(Loc.T("settings.subStartupCheck"), _checkSubs));
        return UiKit.Card(body);
    }

    private Control BuildDataCard()
    {
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(UiKit.SectionHeader("settings.data"));
        foreach (var (labelKey, path) in new[]
                 {
                     ("settings.dataDir", AppPaths.DataRoot),
                     ("settings.profilesDir", AppPaths.ProfilesDir),
                     ("settings.rulesDir", AppPaths.RulesDir),
                     ("settings.subsDir", AppPaths.SubscriptionsDir),
                     ("settings.logsDir", AppPaths.LogsDir),
                     ("settings.coreLogsDir", AppPaths.CoreLogsDir),
                 })
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var text = new StackPanel { Spacing = 1 };
            text.Children.Add(UiKit.Text(Loc.T(labelKey), "fieldLabel"));
            var pathText = UiKit.Text(path, "caption", wrap: true);
            pathText.Cursor = UiKit.HandCursor;
            pathText.PointerPressed += (_, _) => AppHost.OpenInExplorer(path);
            text.Children.Add(pathText);
            Grid.SetColumn(text, 0);
            var open = UiKit.Button("ui.openFolder", () => AppHost.OpenInExplorer(path), "link");
            Grid.SetColumn(open, 1);
            row.Children.Add(text);
            row.Children.Add(open);
            body.Children.Add(row);
        }
        return UiKit.Card(body);
    }

    private Control BuildAboutCard()
    {
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(UiKit.SectionHeader("settings.about"));
        body.Children.Add(UiKit.Caption(Loc.T("settings.aboutText")));
        body.Children.Add(UiKit.Caption(Loc.T("settings.license")));
        body.Children.Add(UiKit.Link("github.com/database64128/shadowsocks-go", () => AppHost.OpenHttpsUrl("https://github.com/database64128/shadowsocks-go")));
        return UiKit.Card(body);
    }

    // -----------------------------------------------------------------------
    // Core
    // -----------------------------------------------------------------------

    private async Task BrowseCoreAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
            return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("settings.corePath"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Executable") { Patterns = OperatingSystem.IsWindows() ? ["*.exe"] : ["*"] },
            ],
        });
        if (_disposed || files.Count == 0)
            return;
        _corePath.Text = files[0].TryGetLocalPath() ?? files[0].Path.ToString();
    }

    private async Task DetectAsync()
    {
        var found = CoreService.LocateExecutable(AppHost.Settings);
        if (found.Length == 0)
        {
            if (!_disposed && Window is not null)
                await Dialogs.InfoAsync(Window, Loc.T("settings.coreMissing"), Loc.T("home.coreHint"));
            return;
        }
        if (_disposed)
            return;
        _corePath.Text = found;
        await RefreshVersionAsync();
    }

    private async Task RefreshVersionAsync()
    {
        if (_disposed)
            return;
        var prev = _versionCts;
        if (prev is not null)
        {
            try { prev.Cancel(); } catch { }
            prev.Dispose();
        }
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_appUpdateCts.Token);
        _versionCts = cts;

        var core = CoreService.LocateExecutable(AppHost.Settings);
        if (core.Length == 0)
        {
            _versionText.Text = Loc.T("settings.coreMissing");
            _versionText.Foreground = UiKit.DangerSolidBrush;
            return;
        }
        _versionText.Text = Loc.T("settings.detecting");
        _versionText.Foreground = UiKit.SecondaryBrush;
        var version = await CoreService.GetVersionAsync(core, cts.Token);
        if (_disposed || cts.IsCancellationRequested)
            return;
        _versionText.Text = version.Length == 0
            ? Loc.T("settings.coreVersion") + ": ?"
            : Loc.T("settings.coreVersion") + ": " + version;
        _versionText.Foreground = version.Length == 0 ? UiKit.WarningSolidBrush : UiKit.SuccessSolidBrush;
    }

    private async Task CheckUpdateAsync()
    {
        if (_coreUpdateBusy || _disposed)
            return;
        _coreUpdateBusy = true;
        _download.IsEnabled = false;
        try
        {
            var core = CoreService.LocateExecutable(AppHost.Settings);
            var version = core.Length > 0 ? await CoreService.GetVersionAsync(core, _appUpdateCts.Token) : "";
            if (_disposed)
                return;
            _updateText.Text = Loc.T("ui.loading");
            _updateText.Foreground = UiKit.SecondaryBrush;
            _release = await CoreService.CheckLatestReleaseAsync(version, _appUpdateCts.Token);
            if (_disposed)
                return;
            if (_release is null)
            {
                _updateText.Text = Loc.F("settings.updateFailed", "GitHub API request failed");
                _updateText.Foreground = UiKit.DangerSolidBrush;
                return;
            }

            var details = Loc.T("settings.latestVersion") + ": " + _release.TagName +
                          (_release.AssetName is { } an ? " · " + an : "");
            if (_release.HasUpdate)
            {
                _updateText.Text = Loc.F("settings.updateAvailable", _release.TagName) + "\n" + details;
                _updateText.Foreground = UiKit.WarningSolidBrush;
                _download.IsEnabled = _release.AssetUrl is not null;
            }
            else
            {
                _updateText.Text = Loc.T("settings.upToDate") + "\n" + details;
                _updateText.Foreground = UiKit.SuccessSolidBrush;
                _download.IsEnabled = _release.AssetUrl is not null; // allow reinstalling
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Diag.Exception("SettingsPage.CheckUpdate", ex);
            if (!_disposed)
            {
                _updateText.Text = Loc.F("settings.updateFailed", ex.Message);
                _updateText.Foreground = UiKit.DangerSolidBrush;
            }
        }
        finally
        {
            _coreUpdateBusy = false;
        }
    }

    private async Task DownloadCoreAsync()
    {
        if (_coreUpdateBusy || _disposed)
            return;
        if (_release is null)
        {
            await CheckUpdateAsync();
            if (_disposed || _release is null)
                return;
        }
        _coreUpdateBusy = true;
        _download.IsEnabled = false;
        try
        {
            var (ok, message) = await AppHost.Core.DownloadCoreAsync(_release, new Progress<(long, long)>(p =>
            {
                if (_disposed)
                    return;
                var pct = p.Item2 > 0 ? (int)Math.Clamp(p.Item1 * 100 / p.Item2, 0, 100) : 0;
                _updateText.Text = Loc.F("ui.downloading", pct);
            }), _appUpdateCts.Token);
            if (_disposed)
                return;
            _updateText.Text = ok ? Loc.F("settings.updateDone", message) : Loc.F("settings.updateFailed", message);
            _updateText.Foreground = ok ? UiKit.SuccessSolidBrush : UiKit.DangerSolidBrush;
            await RefreshVersionAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Diag.Exception("SettingsPage.DownloadCore", ex);
            if (!_disposed)
            {
                _updateText.Text = Loc.F("settings.updateFailed", ex.Message);
                _updateText.Foreground = UiKit.DangerSolidBrush;
            }
        }
        finally
        {
            _coreUpdateBusy = false;
            if (!_disposed)
                _download.IsEnabled = _release?.AssetUrl is not null;
        }
    }

    // -----------------------------------------------------------------------
    // GUI self-update
    // -----------------------------------------------------------------------

    private void RefreshAppVersion()
    {
        _appVersionText.Text = Loc.F("settings.appVersion", AppUpdateService.CurrentVersionFull);
        if (!AppUpdateService.CanSelfUpdate(out _))
        {
            SetAppUpdateText(Loc.T("settings.appUpdateUnsupported"), "#D97706");
            _appInstall.IsEnabled = false;
            return;
        }

        SetAppUpdateText(Loc.T("settings.appUpdateIdle"), UiKit.SecondaryColorHex);
        _appInstall.IsEnabled = false;
    }

    private async Task CheckAppUpdateAsync()
    {
        if (_appUpdateBusy || _disposed)
            return;

        _appUpdateBusy = true;
        _appCheck.IsEnabled = false;
        _appInstall.IsEnabled = false;
        SetAppUpdateText(Loc.T("settings.checkingAppUpdate"), UiKit.SecondaryColorHex);
        try
        {
            var release = await AppUpdateService.CheckLatestReleaseAsync(AppHost.Settings.UpdateChannel, _appUpdateCts.Token);
            if (_disposed)
                return;
            _appRelease = release;

            var tagLabel = release.IsPrerelease
                ? $"{release.TagName} ({Loc.T("settings.prereleaseTag")})"
                : release.TagName;
            if (release.HasUpdate)
            {
                var asset = release.AssetName is { Length: > 0 } name ? "\n" + name : "";
                SetAppUpdateText(Loc.F("settings.appUpdateAvailable", tagLabel) + asset, "#D97706");
                _appInstall.IsEnabled = release.AssetUrl is not null && AppUpdateService.CanSelfUpdate(out _);
            }
            else
            {
                SetAppUpdateText(Loc.F("settings.appUpdateLatest", tagLabel), "#16A34A");
                _appInstall.IsEnabled = false;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Diag.Exception("SettingsPage.CheckAppUpdate", ex);
            if (!_disposed)
            {
                // Show the real reason (unreachable host, timeout, HTTP status, rate limit)
                // instead of a blanket "GitHub API request failed".
                var reason = ex is AppUpdateException || ex is HttpRequestException { StatusCode: not null }
                    ? ex.Message
                    : ex.GetBaseException().Message;
                SetAppUpdateText(Loc.F("settings.appUpdateFailed", reason), "#DC2626");
            }
        }
        finally
        {
            _appUpdateBusy = false;
            if (!_disposed)
                _appCheck.IsEnabled = true;
        }
    }

    private async Task InstallAppUpdateAsync()
    {
        if (_appUpdateBusy || _disposed || _appRelease is not { HasUpdate: true, AssetUrl: not null })
            return;
        if (!AppUpdateService.CanSelfUpdate(out _))
        {
            SetAppUpdateText(Loc.T("settings.appUpdateUnsupported"), "#D97706");
            return;
        }

        var owner = Window;
        if (owner is null)
            return;
        _appUpdateBusy = true;
        _appCheck.IsEnabled = false;
        _appInstall.IsEnabled = false;
        try
        {
            var confirmed = await Dialogs.ConfirmAsync(
                owner,
                Loc.T("settings.appUpdateConfirmTitle"),
                Loc.F("settings.appUpdateConfirmBody", _appRelease.TagName),
                "settings.appUpdateRestart");
            if (!confirmed || _disposed)
                return;

            SetAppUpdateText(Loc.F("settings.appUpdateDownloading", 0), UiKit.SecondaryColorHex);
            var progress = new Progress<(long Received, long Total)>(p =>
            {
                if (_disposed)
                    return;
                var pct = p.Total > 0 ? (int)Math.Clamp(p.Received * 100 / p.Total, 0, 100) : 0;
                SetAppUpdateText(Loc.F("settings.appUpdateDownloading", pct), UiKit.SecondaryColorHex);
            });

            var result = await AppUpdateService.DownloadAsync(_appRelease, progress, _appUpdateCts.Token);
            if (_disposed)
                return;
            if (!result.Ok)
            {
                SetAppUpdateText(Loc.F("settings.appUpdateFailed", result.Message), "#DC2626");
                return;
            }

            SetAppUpdateText(Loc.T("settings.appUpdateReady"), "#16A34A");
            if (!AppUpdateService.StartUpdater(result.StagedExePath, out var error))
            {
                SetAppUpdateText(Loc.F("settings.appUpdateFailed", error), "#DC2626");
                return;
            }

            AppHost.SaveCurrent();
            AppSettingsStore.Flush();
            SetAppUpdateText(Loc.T("settings.appUpdateRestarting"), "#16A34A");
            await AppHost.Core.StopAsync();
            await Task.Delay(250);
            if (owner is MainWindow mainWindow)
                mainWindow.CloseForUpdate();
            else
                owner.Close();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Diag.Exception("SettingsPage.InstallAppUpdate", ex);
            if (!_disposed)
                SetAppUpdateText(Loc.F("settings.appUpdateFailed", ex.Message), "#DC2626");
        }
        finally
        {
            _appUpdateBusy = false;
            if (!_disposed)
            {
                _appCheck.IsEnabled = true;
                _appInstall.IsEnabled = _appRelease is { HasUpdate: true, AssetUrl: not null };
            }
        }
    }

    private void SetAppUpdateText(string text, string colorHex)
    {
        _appUpdateText.Text = text;
        _appUpdateText.Foreground = UiKit.Brush(colorHex);
    }

    public void Dispose()
    {
        _disposed = true;
        _versionDebounce.Stop();
        _proxyBypassDebounce.Stop();
        if (_versionCts is { } vcts)
        {
            _versionCts = null;
            try { vcts.Cancel(); } catch { }
            vcts.Dispose();
        }
        AppHost.ProfilesChanged -= OnProfilesChanged;
        try { _appUpdateCts.Cancel(); } catch { }
        _appUpdateCts.Dispose();
    }
}
