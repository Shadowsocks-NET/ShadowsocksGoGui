using System;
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
    private readonly NativeMenuItem _openItem;
    private readonly NativeMenuItem _startItem;
    private readonly NativeMenuItem _stopItem;
    private readonly NativeMenuItem _exitItem;
    private readonly Action _showWindow;
    private readonly Action _exitApplication;
    private readonly Func<Task> _startCore;
    private readonly Func<Task> _stopCore;
    private bool _disposed;

    public TrayIconController(
        Action showWindow,
        Action exitApplication,
        Func<Task> startCore,
        Func<Task> stopCore)
    {
        _showWindow = showWindow;
        _exitApplication = exitApplication;
        _startCore = startCore;
        _stopCore = stopCore;

        _openItem = new NativeMenuItem(Loc.T("tray.open"));
        _startItem = new NativeMenuItem(Loc.T("tray.startCore"));
        _stopItem = new NativeMenuItem(Loc.T("tray.stopCore"));
        _exitItem = new NativeMenuItem(Loc.T("tray.exit"));

        _openItem.Click += (_, _) => _showWindow();
        _startItem.Click += (_, _) => RunMenuActionAsync(_startCore);
        _stopItem.Click += (_, _) => RunMenuActionAsync(_stopCore);
        _exitItem.Click += (_, _) => _exitApplication();

        var menu = new NativeMenu();
        menu.Items.Add(_openItem);
        menu.Items.Add(_startItem);
        menu.Items.Add(_stopItem);
        menu.Items.Add(_exitItem);

        _tray = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://ShadowsocksGoGui/Assets/app.png"))),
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
        Loc.Changed += OnLanguageChanged;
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
        _exitItem.Header = Loc.T("tray.exit");
        UpdateState();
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
        return $"{Loc.T("app.title")} · {profile} · {state}";
    }

    private async void RunMenuActionAsync(Func<Task> action)
    {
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
            UpdateState();
        }
    }

    private void OnStateChanged(object? sender, EventArgs e) => UpdateState();

    private void OnProfileChanged(object? sender, EventArgs e) => UpdateState();

    private void OnLanguageChanged(object? sender, EventArgs e) => RefreshText();

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        AppHost.Core.StateChanged -= OnStateChanged;
        AppHost.ProfileChanged -= OnProfileChanged;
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
