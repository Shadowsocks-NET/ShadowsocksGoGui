using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Ui;

/// <summary>Owns the Windows notification-area icon and its native menu.</summary>
public sealed class TrayIconController : IDisposable
{
    private readonly TrayIcon _tray;
    private readonly TrayIcons _icons;
    private readonly WindowIcon _defaultIcon;
    private SeasonalKind _season = SeasonalKind.None;
    private readonly NativeMenuItem _openItem;
    private readonly NativeMenuItem _startItem;
    private readonly NativeMenuItem _stopItem;
    private readonly NativeMenuItem _profilesItem;
    private readonly NativeMenuItem _exitItem;
    private readonly NativeMenu _profilesMenu;
    private readonly Action _showWindow;
    private readonly Action _exitApplication;
    private readonly Func<Task> _startCore;
    private readonly Func<Task> _stopCore;
    private readonly Func<string, Task> _switchProfile;
    private bool _actionBusy;
    private bool _disposed;

    public TrayIconController(
        Action showWindow,
        Action exitApplication,
        Func<Task> startCore,
        Func<Task> stopCore,
        Func<string, Task> switchProfile)
    {
        _showWindow = showWindow;
        _exitApplication = exitApplication;
        _startCore = startCore;
        _stopCore = stopCore;
        _switchProfile = switchProfile;

        _openItem = new NativeMenuItem(Loc.T("tray.open"));
        _startItem = new NativeMenuItem(Loc.T("tray.startCore"));
        _stopItem = new NativeMenuItem(Loc.T("tray.stopCore"));
        _profilesItem = new NativeMenuItem(Loc.T("tray.profiles"));
        _exitItem = new NativeMenuItem(Loc.T("tray.exit"));
        _profilesMenu = new NativeMenu();
        _profilesItem.Menu = _profilesMenu;
        _profilesItem.ToolTip = Loc.T("tray.profileSwitchHint");

        _openItem.Click += (_, _) => _showWindow();
        _startItem.Click += (_, _) => RunMenuActionAsync(_startCore);
        _stopItem.Click += (_, _) => RunMenuActionAsync(_stopCore);
        _exitItem.Click += (_, _) => _exitApplication();

        var menu = new NativeMenu();
        menu.Items.Add(_openItem);
        menu.Items.Add(_startItem);
        menu.Items.Add(_stopItem);
        menu.Items.Add(_profilesItem);
        menu.Items.Add(_exitItem);

        using var iconStream = AssetLoader.Open(new Uri("avares://ShadowsocksGoGui/Assets/app.png"));
        _defaultIcon = new WindowIcon(iconStream);
        _tray = new TrayIcon
        {
            Icon = _defaultIcon,
            Menu = menu,
            ToolTipText = BuildToolTipText(),
        };
        _tray.Clicked += (_, _) => _showWindow();
        _tray.IsVisible = true;

        _icons = new TrayIcons { _tray };
        if (Application.Current is { } app)
            TrayIcon.SetIcons(app, _icons);

        AppHost.Core.StateChanged += OnStateChanged;
        AppHost.ProfileChanged += OnProfileChanged;
        AppHost.ProfilesChanged += OnProfilesChanged;
        Loc.Changed += OnLanguageChanged;
        RefreshProfilesMenu();
        UpdateState();
    }

    public bool IsVisible => !_disposed && _tray.IsVisible;

    public void RefreshText()
    {
        if (_disposed)
            return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RefreshText);
            return;
        }
        _openItem.Header = Loc.T("tray.open");
        _startItem.Header = Loc.T("tray.startCore");
        _stopItem.Header = Loc.T("tray.stopCore");
        _profilesItem.Header = Loc.T("tray.profiles");
        _profilesItem.ToolTip = Loc.T("tray.profileSwitchHint");
        _exitItem.Header = Loc.T("tray.exit");
        RefreshProfilesMenu();
        UpdateState();
    }

    public void SetSeason(SeasonalKind kind)
    {
        if (_disposed)
            return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetSeason(kind));
            return;
        }
        _season = kind;
        _tray.Icon = kind == SeasonalKind.None
            ? _defaultIcon
            : SeasonalIconFactory.GetWindowIcon(kind) ?? _defaultIcon;
        _tray.ToolTipText = BuildToolTipText();
    }

    public void UpdateState()
    {
        if (_disposed)
            return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(UpdateState);
            return;
        }
        var running = AppHost.Core.IsRunning;
        _startItem.IsEnabled = !running && AppHost.CurrentProfileName is { Length: > 0 };
        _stopItem.IsEnabled = running;
        _tray.ToolTipText = BuildToolTipText();
    }

    private string BuildToolTipText()
    {
        var profile = AppHost.CurrentProfileName is { Length: > 0 } name ? name : Loc.T("ui.noProfiles");
        var state = AppHost.Core.IsRunning ? Loc.T("ui.running") : Loc.T("ui.notRunning");
        var nameKey = SeasonalTheme.NameKey(_season);
        return nameKey.Length > 0
            ? $"{Loc.T("app.title")} · {Loc.T(nameKey)} · {profile} · {state}"
            : $"{Loc.T("app.title")} · {profile} · {state}";
    }

    private void OnStateChanged(object? sender, EventArgs e) => UpdateState();

    private void OnProfileChanged(object? sender, EventArgs e)
    {
        RefreshProfilesMenu();
        UpdateState();
    }

    private void OnProfilesChanged(object? sender, EventArgs e) => RefreshProfilesMenu();

    private void RefreshProfilesMenu()
    {
        if (_disposed)
            return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RefreshProfilesMenu);
            return;
        }

        _profilesMenu.Items.Clear();
        var names = AppHost.Profiles()
            .Where(p => !p.IsBroken)
            .Select(p => p.Name)
            .ToList();
        if (names.Count == 0)
        {
            _profilesMenu.Items.Add(new NativeMenuItem(Loc.T("tray.noProfiles")) { IsEnabled = false });
            _profilesItem.IsEnabled = false;
            return;
        }

        var current = AppHost.CurrentProfileName;
        foreach (var name in names)
        {
            var isCurrent = string.Equals(name, current, StringComparison.Ordinal);
            var item = new NativeMenuItem(isCurrent ? "✓ " + name : name)
            {
                IsEnabled = !isCurrent,
            };
            var captured = name;
            item.Click += (_, _) => RunMenuActionAsync(() => _switchProfile(captured));
            _profilesMenu.Items.Add(item);
        }
        _profilesItem.IsEnabled = true;
    }

    private async void RunMenuActionAsync(Func<Task> action)
    {
        if (_disposed || _actionBusy)
            return;
        _actionBusy = true;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Diag.Exception("Tray action", ex);
        }
        finally
        {
            _actionBusy = false;
            UpdateState();
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => RefreshText();

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        AppHost.Core.StateChanged -= OnStateChanged;
        AppHost.ProfileChanged -= OnProfileChanged;
        AppHost.ProfilesChanged -= OnProfilesChanged;
        Loc.Changed -= OnLanguageChanged;
        try
        {
            _tray.IsVisible = false;
            _tray.Dispose();
        }
        catch
        {
        }
        try
        {
            _icons.Remove(_tray);
            if (Application.Current is { } app)
                TrayIcon.SetIcons(app, _icons);
        }
        catch
        {
        }
    }
}
