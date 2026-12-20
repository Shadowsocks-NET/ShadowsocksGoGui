using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Models;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Ui;

/// <summary>Profile list plus a graphical editor for every field of one shadowsocks-go JSON file.</summary>
public sealed class ProfilesPage : UserControl, IDisposable
{
    private readonly StackPanel _listHost = new() { Spacing = 2 };
    private readonly StackPanel _editorHost = new() { Spacing = 0 };
    private StackPanel _validationHost = new() { Spacing = 4 };
    private TextBlock _saveStatus = UiKit.Text("", "caption");
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _validationTimer;
    private readonly FormBuilder _form;

    private ConfigFile? _config;
    private string? _editingProfile;
    private string? _loadError;
    private Button? _activateButton;
    private TextBlock? _inactiveHint;
    private Border? _restartBanner;
    private TextBlock? _restartSummary;
    private Button? _restartButton;
    private Button? _diffButton;
    private bool _loading;
    private bool _dirty;
    private bool _switching;
    private bool _restarting;
    private bool _disposed;

    public ProfilesPage()
    {
        _form = new FormBuilder(AppHost.Settings.ShowInlineHelp);
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            if (!_disposed)
                SaveNow();
        };
        _validationTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _validationTimer.Tick += (_, _) =>
        {
            _validationTimer.Stop();
            if (!_disposed)
                RefreshValidation();
        };

        var left = new Border { Width = 270, Margin = new Thickness(0, 0, 14, 0), Padding = new Thickness(14) };
        left.Classes.Add("card");
        var leftPanel = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        var leftTitle = UiKit.Key("profiles.list", "sectionTitle");
        leftTitle.Margin = new Thickness(0, 0, 0, 10);
        leftPanel.Children.Add(leftTitle);
        var listScroll = new ScrollViewer { Content = _listHost, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        listScroll.Margin = new Thickness(0, 0, 0, 10);
        Grid.SetRow(listScroll, 1);
        leftPanel.Children.Add(listScroll);
        var leftButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        leftButtons.Children.Add(UiKit.Button("profiles.new", () => _ = CreateProfileAsync(), "primary"));
        leftButtons.Children.Add(UiKit.Button("ui.import", () => _ = ImportProfileAsync(), "ghost"));
        Grid.SetRow(leftButtons, 2);
        leftPanel.Children.Add(leftButtons);
        left.Child = leftPanel;

        var right = new ScrollViewer
        {
            Content = _editorHost,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0),
        };

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 1);
        columns.Children.Add(left);
        columns.Children.Add(right);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        root.Children.Add(UiKit.PageHeader("profiles.title", "profiles.subtitle"));
        Grid.SetRow(columns, 1);
        root.Children.Add(columns);
        Content = root;

        AppHost.ProfileChanged += OnProfileChanged;
        AppHost.ProfilesChanged += OnProfilesChanged;
        AppHost.RestartNeededChanged += OnRestartStateChanged;
        AppHost.Core.StateChanged += OnRestartStateChanged;
        CfgObject.AnyChanged += OnConfigChanged;
        BuildProfileList();
        LoadEditor(AppHost.CurrentProfileName);
    }

    private Window? Window => TopLevel.GetTopLevel(this) as Window;

    // -----------------------------------------------------------------------
    // Left list
    // -----------------------------------------------------------------------

    private void OnProfilesChanged(object? sender, EventArgs e) => BuildProfileList();

    private void OnProfileChanged(object? sender, EventArgs e)
    {
        // If the edited profile just became active, align the editor with the active object
        // unless there are unsaved edits that should not be discarded.
        if (_editingProfile is not null && _editingProfile == AppHost.CurrentProfileName && !_dirty)
        {
            LoadEditor(_editingProfile);
            return;
        }

        // Keep an explicitly opened editor on its own profile. Only follow the active profile
        // when nothing is open or when the edited file disappeared (delete/rename).
        if (_editingProfile is null || !File.Exists(ProfileStore.PathFor(_editingProfile)))
        {
            LoadEditor(AppHost.CurrentProfileName);
            return;
        }

        BuildProfileList();
        RefreshActiveState();
    }

    private void BuildProfileList()
    {
        _listHost.Children.Clear();
        var profiles = AppHost.Profiles();
        if (profiles.Count == 0)
        {
            _listHost.Children.Add(UiKit.Empty("profiles.noProfiles"));
            return;
        }

        foreach (var profile in profiles)
        {
            var isActive = profile.Name == AppHost.CurrentProfileName;
            var isEditing = profile.Name == _editingProfile;
            var title = new StackPanel { Spacing = 2 };
            var nameRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            var name = UiKit.Text(profile.Name, null, size: 13);
            name.FontWeight = FontWeight.SemiBold;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(name, 0);
            nameRow.Children.Add(name);
            var badgeCol = 1;
            if (isActive)
            {
                var activeBadge = UiKit.Badge(Loc.T("profiles.activeBadge"), "#16A34A");
                activeBadge.Margin = new Thickness(6, 0, 0, 0);
                Grid.SetColumn(activeBadge, badgeCol++);
                nameRow.Children.Add(activeBadge);
            }
            if (profile.IsBroken)
            {
                var brokenBadge = UiKit.Badge(Loc.T("profiles.invalidBadge"), "#DC2626");
                brokenBadge.Margin = new Thickness(6, 0, 0, 0);
                Grid.SetColumn(brokenBadge, badgeCol);
                nameRow.Children.Add(brokenBadge);
            }
            title.Children.Add(nameRow);
            if (!profile.IsBroken)
                title.Children.Add(UiKit.Text(Loc.F("profiles.counts", profile.Servers, profile.Clients, profile.Routes), "caption"));

            var border = new Border
            {
                Child = title,
                Padding = new Thickness(10, 8),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(isEditing ? (UiKit.IsDark ? Color.Parse("#1B2A44") : Color.Parse("#E8EFFE")) : Colors.Transparent),
                BorderBrush = new SolidColorBrush(isEditing ? (UiKit.IsDark ? Color.Parse("#3B6FD4") : Color.Parse("#B9CFF9")) : Colors.Transparent),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 2),
                Cursor = UiKit.HandCursor,
            };
            ToolTip.SetTip(border, $"{profile.Name}\n{Loc.T("profiles.editHint")}");
            border.PointerPressed += (_, _) => OpenProfile(profile.Name);
            _listHost.Children.Add(border);
        }
    }

    private void OpenProfile(string name)
    {
        if (_switching || name == _editingProfile)
            return;
        if (_dirty && !SaveNow())
            return;
        LoadEditor(name);
    }

    private void RefreshActiveState()
    {
        var isActive = _editingProfile is not null && _editingProfile == AppHost.CurrentProfileName;
        if (_activateButton is not null)
            _activateButton.IsVisible = !isActive;
        if (_inactiveHint is not null)
            _inactiveHint.IsVisible = !isActive;
        RefreshRestartBanner();
    }

    private void OnRestartStateChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed)
                RefreshRestartBanner();
        });

    private void RefreshRestartBanner()
    {
        if (_restartBanner is null)
            return;
        var isActive = _editingProfile is not null && _editingProfile == AppHost.CurrentProfileName;
        var show = isActive && AppHost.Core.IsRunning && AppHost.ActiveProfileModifiedWhileRunning;
        _restartBanner.IsVisible = show;
        if (show && _restartSummary is not null)
        {
            var summary = ConfigDiff.FormatSummary(
                AppHost.RunningConfigDiffs,
                (count, list) => Loc.F("ui.diffSummary", count, list),
                extra => Loc.F("ui.diffMore", extra));
            _restartSummary.Text = summary;
            _restartSummary.IsVisible = summary.Length > 0;
        }
        if (_restartButton is not null)
            _restartButton.IsEnabled = !_restarting && !_switching;
        if (_diffButton is not null)
            _diffButton.IsVisible = AppHost.RunningConfigDiffs.Count > 0;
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

    private async Task RestartCoreAsync()
    {
        var owner = Window;
        if (_restarting || _switching || owner is null)
            return;
        if (_dirty && !SaveNow())
            return;
        _restarting = true;
        RefreshRestartBanner();
        try
        {
            var outcome = await ProfileSwitcher.RestartCurrentAsync(owner, msg =>
            {
                if (!_disposed)
                    _saveStatus.Text = msg;
            });
            if (!_disposed && outcome.Started)
                _saveStatus.Text = Loc.T("ui.running");
        }
        catch (Exception ex)
        {
            Diag.Exception("ProfilesPage.RestartCore", ex);
            if (!_disposed)
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), ex.Message);
        }
        finally
        {
            _restarting = false;
            if (!_disposed)
                RefreshRestartBanner();
        }
    }

    // -----------------------------------------------------------------------
    // Editor
    // -----------------------------------------------------------------------

    private void LoadEditor(string? name)
    {
        _saveTimer.Stop();
        _validationTimer.Stop();
        _form.ClearSubscriptions();
        _editorHost.Children.Clear();
        _validationHost = new StackPanel { Spacing = 4 };
        _validationHost.Children.Clear();
        _saveStatus = UiKit.Text("", "caption");
        _loading = true;

        _editingProfile = name;
        _config = null;
        _loadError = null;
        _activateButton = null;
        _inactiveHint = null;
        _restartBanner = null;
        _restartSummary = null;
        _restartButton = null;
        _diffButton = null;
        _form.ProfileName = name;
        _dirty = false;
        _saveStatus.Text = "";

        if (name is null)
        {
            var empty = UiKit.Stack(10,
                UiKit.Key("profiles.noProfiles", "pageSubtitle"),
                UiKit.Row(8,
                    UiKit.Button("profiles.new", () => _ = CreateProfileAsync(), "primary"),
                    UiKit.Button("ui.import", () => _ = ImportProfileAsync(), "ghost")));
            empty.Margin = new Thickness(0, 10, 0, 0);
            _editorHost.Children.Add(empty);
            _loading = false;
            RefreshActiveState();
            BuildProfileList();
            return;
        }

        if (name == AppHost.CurrentProfileName && AppHost.CurrentConfig is not null)
        {
            _config = AppHost.CurrentConfig;
            _loadError = AppHost.LoadError;
        }
        else
        {
            try
            {
                _config = ProfileStore.Load(name);
            }
            catch (Exception ex)
            {
                _loadError = ex.Message;
            }
        }

        if (_config is null)
        {
            var brokenTitle = UiKit.Text(name, null, size: 20);
            brokenTitle.FontWeight = FontWeight.SemiBold;
            var brokenPath = UiKit.Text(ProfileStore.PathFor(name), "caption", wrap: true);
            brokenPath.Cursor = UiKit.HandCursor;
            brokenPath.PointerPressed += (_, _) => AppHost.OpenInExplorer(ProfileStore.PathFor(name));
            var brokenError = UiKit.Text(Loc.F("profiles.loadFailed", _loadError ?? ""), null, wrap: true);
            brokenError.Foreground = new SolidColorBrush(Color.Parse(UiKit.IsDark ? "#F87171" : "#DC2626"));

            var brokenActions = new WrapPanel { Orientation = Orientation.Horizontal };
            brokenActions.Children.Add(Pad(UiKit.Button("ui.reload", ReloadEditedProfile, "ghost")));
            brokenActions.Children.Add(Pad(UiKit.Button("profiles.rawJson", () => _ = ShowRawJsonAsync(), "primary")));
            brokenActions.Children.Add(Pad(UiKit.Button("ui.rename", () => _ = RenameAsync(), "ghost")));
            brokenActions.Children.Add(Pad(UiKit.Button("ui.delete", () => _ = DeleteAsync(), "dangerLink")));

            _editorHost.Children.Add(UiKit.Card(UiKit.Stack(8, brokenTitle, brokenPath, brokenError, brokenActions)));
            _loading = false;
            RefreshActiveState();
            BuildProfileList();
            return;
        }

        _form.Context = _config;
        BuildEditor(name, _config);
        _loading = false;
        RefreshValidation();
        RefreshActiveState();
        BuildProfileList();
    }

    private void ReloadEditedProfile()
    {
        if (_editingProfile is null)
            return;
        if (_editingProfile == AppHost.CurrentProfileName)
        {
            // ReloadCurrent fires ProfileChanged -> OnProfileChanged, which reloads the editor when !_dirty.
            _dirty = false;
            AppHost.ReloadCurrent();
            return;
        }
        LoadEditor(_editingProfile);
    }

    private void OnConfigChanged(object? sender, EventArgs e)
    {
        if (_loading || _config is null || sender is not object changed || !_config.Contains(changed))
            return;
        _dirty = true;
        _saveStatus.Text = Loc.T("ui.unsaved");
        _saveTimer.Stop();
        _saveTimer.Start();
        _validationTimer.Stop();
        _validationTimer.Start();
        ChoiceHub.Notify();
    }

    private bool SaveNow(bool explicitSave = false)
    {
        _saveTimer.Stop();
        if (_config is null || _editingProfile is null)
            return true;
        if (!_dirty)
        {
            if (explicitSave)
                _saveStatus.Text = Loc.T("ui.saved");
            return true;
        }
        try
        {
            ProfileStore.Save(_editingProfile, _config);
            _dirty = false;
            _saveStatus.Text = Loc.F("profiles.savedAt", DateTime.Now.ToString("HH:mm:ss"));
            if (_editingProfile == AppHost.CurrentProfileName && AppHost.Core.IsRunning)
                AppHost.SyncRunningConfigModified(_editingProfile, _config);
            AppHost.NotifyProfilesChanged();
            return true;
        }
        catch (Exception ex)
        {
            _saveStatus.Text = Loc.F("profiles.saveFailed", ex.Message);
            return false;
        }
    }

    private async Task ActivateEditedProfileAsync()
    {
        var name = _editingProfile;
        var owner = Window;
        if (_switching || name is null || name == AppHost.CurrentProfileName || owner is null)
            return;

        if (_dirty && !SaveNow())
            return;

        _switching = true;
        try
        {
            await ProfileSwitcher.SwitchAsync(name, owner);
        }
        catch (Exception ex)
        {
            Diag.Exception("ProfilesPage.ActivateEditedProfile", ex);
            if (!_disposed)
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), ex.Message);
        }
        finally
        {
            _switching = false;
            if (!_disposed)
            {
                if (AppHost.CurrentProfileName == name && !ReferenceEquals(_config, AppHost.CurrentConfig))
                    LoadEditor(name);
                else
                {
                    RefreshActiveState();
                    BuildProfileList();
                }
            }
        }
    }

    private void BuildEditor(string profileName, ConfigFile cfg)
    {
        // Header
        var headerTitle = UiKit.Text(profileName, null, size: 20);
        headerTitle.FontWeight = FontWeight.SemiBold;
        var pathText = UiKit.Text(ProfileStore.PathFor(profileName), "caption", wrap: true);
        pathText.Cursor = UiKit.HandCursor;
        pathText.PointerPressed += (_, _) => AppHost.OpenInExplorer(ProfileStore.PathFor(profileName));

        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(Pad(UiKit.Button("ui.save", () => SaveNow(explicitSave: true), "primary")));
        _activateButton = UiKit.Button("profiles.activate", () => _ = ActivateEditedProfileAsync(), "ghost");
        actions.Children.Add(Pad(_activateButton));
        actions.Children.Add(Pad(UiKit.Button("ui.validate", () => _ = ShowValidationAsync(), "ghost")));
        actions.Children.Add(Pad(UiKit.Button("profiles.rawJson", () => _ = ShowRawJsonAsync(), "ghost")));
        actions.Children.Add(Pad(UiKit.Button("profiles.syncSets", () => SyncSets(), "ghost")));
        actions.Children.Add(Pad(UiKit.Button("ui.duplicate", () => Duplicate(), "ghost")));
        actions.Children.Add(Pad(UiKit.Button("ui.rename", () => _ = RenameAsync(), "ghost")));
        actions.Children.Add(Pad(UiKit.Button("ui.export", () => _ = ExportAsync(), "ghost")));
        actions.Children.Add(Pad(UiKit.Button("ui.delete", () => _ = DeleteAsync(), "dangerLink")));

        var headerStack = new StackPanel { Spacing = 6 };
        headerStack.Children.Add(headerTitle);
        headerStack.Children.Add(pathText);
        headerStack.Children.Add(actions);
        _inactiveHint = UiKit.Text(Loc.T("profiles.inactiveHint"), "caption", wrap: true);
        headerStack.Children.Add(_inactiveHint);
        headerStack.Children.Add(_saveStatus);
        _editorHost.Children.Add(UiKit.Card(headerStack));

        _restartButton = UiKit.Button("ui.restartCore", () => _ = RestartCoreAsync(), "primary");
        _diffButton = UiKit.Button("ui.viewChanges", () => _ = ShowConfigDiffAsync(), "ghost");
        var bannerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var bannerText = UiKit.Text(Loc.T("ui.restartNeeded"), null, size: 12.5, wrap: true);
        bannerText.FontWeight = FontWeight.SemiBold;
        bannerText.Foreground = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#FCD34D") : Color.Parse("#92400E"));
        _restartSummary = UiKit.Text("", "caption", wrap: true);
        _restartSummary.Foreground = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#FDE68A") : Color.Parse("#78350F"));
        _restartSummary.IsVisible = false;
        var bannerInfo = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        bannerInfo.Children.Add(bannerText);
        bannerInfo.Children.Add(_restartSummary);
        var bannerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        bannerActions.Children.Add(_diffButton);
        bannerActions.Children.Add(_restartButton);
        Grid.SetColumn(bannerInfo, 0);
        Grid.SetColumn(bannerActions, 1);
        bannerGrid.Children.Add(bannerInfo);
        bannerGrid.Children.Add(bannerActions);
        _restartBanner = new Border
        {
            Child = bannerGrid,
            Padding = new Thickness(14, 10),
            Margin = new Thickness(0, 0, 0, 12),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#3B2F12") : Color.Parse("#FEF3C7")),
            BorderBrush = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#B45309") : Color.Parse("#F59E0B")),
            BorderThickness = new Thickness(1),
            IsVisible = false,
        };
        _editorHost.Children.Add(_restartBanner);

        _editorHost.Children.Add(UiKit.Card(UiKit.Stack(6,
            UiKit.Key("profiles.validationTitle", "sectionTitle"),
            _validationHost)));

        // Servers
        _editorHost.Children.Add(Section("profiles.sectionServers", "profiles.sectionServersDesc",
            _form.BuildObjectCollection(cfg, cfg.Servers, "server", () => new ServerConfig { Name = "server" }, basePath: "servers")));

        // Clients
        _editorHost.Children.Add(Section("profiles.sectionClients", "profiles.sectionClientsDesc",
            _form.BuildObjectCollection(cfg, cfg.Clients, "client", () => new ClientConfig { Name = "client" }, basePath: "clients")));

        // Groups
        _editorHost.Children.Add(Section("profiles.sectionGroups", "profiles.sectionGroupsDesc",
            _form.BuildObjectCollection(cfg, cfg.ClientGroups, "clientGroup", () =>
            {
                var group = new ClientGroupConfig { Name = "group" };
                group.Tcp.Policy = "round-robin";
                group.Udp.Policy = "round-robin";
                return group;
            }, basePath: "clientGroups")));

        // DNS
        _editorHost.Children.Add(Section("profiles.sectionDns", "profiles.sectionDnsDesc",
            _form.BuildObjectCollection(cfg, cfg.Dns, "resolver", () => new ResolverConfig
            {
                Name = "dns",
                Type = "plain",
                AddrPort = "1.1.1.1:53",
                TcpClientName = cfg.Clients.FirstOrDefault()?.Name ?? "",
            }, basePath: "dns")));

        // Router
        var routerCard = UiKit.Card(UiKit.Stack(0,
            UiKit.SectionHeader("profiles.sectionRouter", "profiles.sectionRouterDesc"),
            _form.BuildGroups(cfg.Router, Schema.Router, basePath: "router")));
        _editorHost.Children.Add(routerCard);

        // API
        _editorHost.Children.Add(UiKit.Card(UiKit.Stack(0,
            UiKit.SectionHeader("profiles.sectionApi", "profiles.sectionApiDesc"),
            _form.BuildGroups(cfg.Api, Schema.Api, basePath: "api"))));

        // Certificates
        _editorHost.Children.Add(UiKit.Card(UiKit.Stack(0,
            UiKit.SectionHeader("profiles.sectionCerts", "profiles.sectionCertsDesc"),
            _form.BuildGroups(cfg.Certs, Schema.CertStore, basePath: "certs"))));

        // Legacy stats
        _editorHost.Children.Add(UiKit.Card(UiKit.Stack(4,
            UiKit.SectionHeader("profiles.sectionStats", "profiles.statsDesc"),
            _form.BuildGroups(cfg.Stats, Schema.Stats, basePath: "stats"))));

        var hint = UiKit.Caption(Loc.T("settings.aboutText"));
        _editorHost.Children.Add(hint);
    }

    private static Control Pad(Control control)
    {
        control.Margin = new Thickness(0, 0, 8, 4);
        return control;
    }

    private Control Section(string titleKey, string descKey, Control body)
    {
        return UiKit.Card(UiKit.Stack(0,
            UiKit.SectionHeader(titleKey, descKey),
            body));
    }

    private void RefreshValidation()
    {
        _validationHost.Children.Clear();
        if (_config is null)
            return;

        var issues = ConfigValidator.Validate(_config, AppHost.CoreDirectory);
        var errors = issues.Count(i => i.Severity == IssueSeverity.Error);
        var warnings = issues.Count(i => i.Severity == IssueSeverity.Warning);

        if (issues.Count == 0)
        {
            _validationHost.Children.Add(BadgeLine(Loc.T("v.ok"), "#16A34A"));
            return;
        }

        var summary = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        if (errors > 0)
            summary.Children.Add(BadgeLine(Loc.F("ui.errorCount", errors), "#DC2626"));
        if (warnings > 0)
            summary.Children.Add(BadgeLine(Loc.F("ui.warningCount", warnings), "#D97706"));
        _validationHost.Children.Add(summary);

        foreach (var issue in issues.Take(10))
        {
            var line = UiKit.Text("• " + issue.Message, null, size: 12, wrap: true);
            line.Foreground = new SolidColorBrush(Color.Parse(issue.Severity == IssueSeverity.Error ? "#DC2626" : "#D97706"));
            _validationHost.Children.Add(line);
        }
        if (issues.Count > 10)
            _validationHost.Children.Add(UiKit.Caption(Loc.F("profiles.moreIssues", issues.Count - 10)));
    }

    private static Control BadgeLine(string text, string color)
    {
        var tb = UiKit.Text(text, null, size: 12);
        tb.FontWeight = FontWeight.SemiBold;
        tb.Foreground = new SolidColorBrush(Color.Parse(color));
        return tb;
    }

    // -----------------------------------------------------------------------
    // Actions
    // -----------------------------------------------------------------------

    private async Task CreateProfileAsync()
    {
        var owner = Window;
        if (owner is null)
            return;
        try
        {
            var result = await Dialogs.NewProfileAsync(owner);
            if (_disposed || result is not { } created)
                return;
            if (_dirty && !SaveNow())
                return;
            var name = AppHost.CreateProfile(created.Name, created.Template, activate: false);
            if (!_disposed && _editingProfile != name)
                LoadEditor(name);
        }
        catch (Exception ex)
        {
            Diag.Exception("ProfilesPage.CreateProfile", ex);
            if (!_disposed)
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), ex.Message);
        }
    }

    private async Task ImportProfileAsync()
    {
        var owner = Window;
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
            return;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T("ui.importTitle"),
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType(Loc.T("ui.fileFilterJson")) { Patterns = new[] { "*.json" } },
                },
            });
            if (_disposed || files.Count == 0)
                return;
            if (_dirty && !SaveNow())
                return;
            var path = files[0].TryGetLocalPath() ?? files[0].Path.ToString();
            var name = ProfileStore.Import(path);
            AppHost.NotifyProfilesChanged();
            if (AppHost.CurrentProfileName is null)
                AppHost.SelectProfile(name, force: true);
            if (!_disposed && _editingProfile != name)
                LoadEditor(name);
        }
        catch (Exception ex)
        {
            Diag.Exception("ProfilesPage.ImportProfile", ex);
            if (!_disposed && owner is not null)
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), ex.Message);
        }
    }

    private void Duplicate()
    {
        if (_editingProfile is null)
            return;
        if (_dirty && !SaveNow())
            return;
        var copy = AppHost.DuplicateProfile(_editingProfile, activate: false);
        if (_editingProfile != copy)
            LoadEditor(copy);
    }

    private async Task RenameAsync()
    {
        var owner = Window;
        if (_editingProfile is null || owner is null)
            return;
        var oldName = _editingProfile;
        try
        {
            var name = await Dialogs.PromptAsync(owner, Loc.T("dialog.renameProfile"), Loc.T("dialog.namePrompt"), oldName);
            if (_disposed || name is null || name.Length == 0 || name == oldName)
                return;
            if (_dirty && !SaveNow())
                return;
            var renamed = AppHost.RenameProfile(oldName, name);
            if (!_disposed && _editingProfile != renamed)
                LoadEditor(renamed);
        }
        catch (Exception ex)
        {
            Diag.Exception("ProfilesPage.Rename", ex);
            if (!_disposed)
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), ex.Message);
        }
    }

    private async Task DeleteAsync()
    {
        var owner = Window;
        if (_editingProfile is null || owner is null)
            return;
        var name = _editingProfile;
        try
        {
            if (AppHost.Settings.ConfirmDestructiveActions)
            {
                if (!await Dialogs.ConfirmAsync(owner, Loc.T("ui.confirmDeleteTitle"), Loc.F("profiles.deleteConfirm", name)))
                    return;
                if (_disposed)
                    return;
            }
            _saveTimer.Stop();
            _validationTimer.Stop();
            if (!await AppHost.DeleteProfileAsync(name))
            {
                if (!_disposed)
                    await Dialogs.InfoAsync(owner, Loc.T("ui.error"), Loc.F("profiles.deleteFailed", name));
                return;
            }
            _dirty = false;
            if (!_disposed && _editingProfile != AppHost.CurrentProfileName)
                LoadEditor(AppHost.CurrentProfileName);
        }
        catch (Exception ex)
        {
            Diag.Exception("ProfilesPage.Delete", ex);
            if (!_disposed)
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), ex.Message);
        }
    }

    private async Task ExportAsync()
    {
        var owner = Window;
        if (_editingProfile is null || owner is null)
            return;
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
            return;
        if (_dirty && !SaveNow())
            return;
        try
        {
            if (!await Dialogs.ConfirmAsync(owner, Loc.T("profiles.exportSecretTitle"),
                    Loc.T("profiles.exportSecretBody"), "ui.export"))
                return;
            if (_disposed)
                return;
            var name = _editingProfile;
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Loc.T("ui.exportTitle"),
                SuggestedFileName = name + ".json",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType(Loc.T("ui.fileFilterJson")) { Patterns = new[] { "*.json" } },
                },
            });
            if (_disposed || file is null)
                return;
            ProfileStore.Export(name, file.TryGetLocalPath() ?? file.Path.ToString());
        }
        catch (Exception ex)
        {
            Diag.Exception("ProfilesPage.Export", ex);
            if (!_disposed)
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), ex.Message);
        }
    }

    private async Task ShowRawJsonAsync()
    {
        var owner = Window;
        if (_editingProfile is null || owner is null)
            return;
        try
        {
            if (!await Dialogs.ConfirmAsync(owner, Loc.T("profiles.rawSecretTitle"),
                    Loc.T("profiles.rawSecretBody"), "ui.open"))
                return;
            if (_disposed || _editingProfile is null)
                return;
            var profileName = _editingProfile;
            var wasBroken = _config is null;
            var json = _config is not null
                ? ConfigJson.Serialize(_config)
                : File.ReadAllText(ProfileStore.PathFor(profileName));
            ConfigFile? parsed = null;
            var edited = await Dialogs.JsonAsync(owner, Loc.T("profiles.rawJson"), json, text =>
            {
                try
                {
                    parsed = ConfigJson.Parse(text);
                    return null;
                }
                catch (Exception ex)
                {
                    return Loc.F("profiles.rawInvalid", ex.Message);
                }
            });
            if (_disposed || edited is null || _editingProfile != profileName)
                return;
            parsed ??= ConfigJson.Parse(edited);
            if (!wasBroken && string.Equals(ConfigJson.Serialize(parsed), json, StringComparison.Ordinal))
                return;
            _saveTimer.Stop();
            ProfileStore.Save(profileName, parsed);
            _dirty = false;
            AppHost.NotifyProfilesChanged();
            if (profileName == AppHost.CurrentProfileName)
                AppHost.ReloadCurrent();
            else
                LoadEditor(profileName);
        }
        catch (Exception ex)
        {
            Diag.Exception("ProfilesPage.ShowRawJson", ex);
            if (!_disposed)
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), Loc.F("profiles.rawInvalid", ex.Message));
        }
    }

    private async Task ShowValidationAsync()
    {
        var owner = Window;
        if (_config is null || owner is null)
            return;
        try
        {
            var issues = ConfigValidator.Validate(_config, AppHost.CoreDirectory);
            if (issues.Count == 0)
            {
                await Dialogs.InfoAsync(owner, Loc.T("profiles.validationTitle"), Loc.T("v.ok"));
                return;
            }
            var text = string.Join("\n\n", issues.Select(i =>
                (i.Severity == IssueSeverity.Error ? "[error] " : "[warn] ") + i.Message + "\n    " + i.Path));
            await Dialogs.InfoAsync(owner, Loc.T("profiles.validationTitle"), text);
        }
        catch (Exception ex)
        {
            Diag.Exception("ProfilesPage.ShowValidation", ex);
        }
    }

    private void SyncSets()
    {
        if (_config is null)
            return;
        var cfg = _config;
        var addedDomain = 0;
        var addedPrefix = 0;

        foreach (var route in cfg.Router.Routes)
        {
            foreach (var name in route.ToDomainSets)
            {
                if (string.IsNullOrWhiteSpace(name) || cfg.Router.DomainSets.Any(s => s.Name == name))
                    continue;
                var info = RuleSetService.Find("domain", name);
                if (info is null)
                    continue;
                cfg.Router.DomainSets.Add(new DomainSetConfig { Name = name, Type = info.DomainSetType, Path = info.Path });
                addedDomain++;
            }

            foreach (var name in route.FromPrefixSets.Concat(route.ToPrefixSets).Concat(route.ToMatchedDomainExpectedPrefixSets))
            {
                if (string.IsNullOrWhiteSpace(name) || cfg.Router.PrefixSets.Any(s => s.Name == name))
                    continue;
                var info = RuleSetService.Find("prefix", name);
                if (info is null)
                    continue;
                cfg.Router.PrefixSets.Add(new PrefixSetConfig { Name = name, Path = info.Path });
                addedPrefix++;
            }
        }

        if (addedDomain == 0 && addedPrefix == 0)
        {
            _saveStatus.Text = Loc.F("profiles.syncSetsDone", 0, 0);
            return;
        }

        cfg.RaiseAnyChanged();
        ChoiceHub.Notify();
        _dirty = true;
        if (!SaveNow() || _editingProfile is null)
            return;
        LoadEditor(_editingProfile);
        _saveStatus.Text = Loc.F("profiles.syncSetsDone", addedDomain, addedPrefix);
    }

    // -----------------------------------------------------------------------
    // Lifetime
    // -----------------------------------------------------------------------

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _saveTimer.Stop();
        _validationTimer.Stop();
        CfgObject.AnyChanged -= OnConfigChanged;
        AppHost.ProfileChanged -= OnProfileChanged;
        AppHost.ProfilesChanged -= OnProfilesChanged;
        AppHost.RestartNeededChanged -= OnRestartStateChanged;
        AppHost.Core.StateChanged -= OnRestartStateChanged;
        _form.ClearSubscriptions();
        if (_dirty)
            SaveNow();
    }
}
