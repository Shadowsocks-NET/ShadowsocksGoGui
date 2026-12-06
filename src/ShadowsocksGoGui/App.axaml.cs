using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ShadowsocksGoGui.Services;
using ShadowsocksGoGui.Ui;

namespace ShadowsocksGoGui;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        try
        {
            Diag.Log("App.Initialize: AppHost");
            AppHost.Initialize();
            AppHost.ApplyTheme();

            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                Diag.Log("App.Initialize: MainWindow");
                var window = new MainWindow();
                desktop.MainWindow = window;
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                SingleInstanceService.ActivationRequested += (_, _) =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(window.ShowFromTray);
                SingleInstanceService.StartListening();
                if ((StartupOptions.StartMinimized || AppHost.Settings.StartMinimized) && window.CanHideToTray)
                {
                    Diag.Log("App.Initialize: startup minimized to tray");
                    window.ShowInTaskbar = false;
                    window.WindowState = WindowState.Minimized;
                }
                window.Closed += (_, _) => desktop.Shutdown();
                desktop.Exit += (_, _) =>
                {
                    AppHost.SaveCurrent();
                    try { AppHost.Core.StopAsync().GetAwaiter().GetResult(); } catch { }
                    SystemProxyService.Disable();
                };
                Diag.Log("App.Initialize: MainWindow created");
            }
        }
        catch (Exception ex)
        {
            Diag.Exception("OnFrameworkInitializationCompleted", ex);
            throw;
        }

        base.OnFrameworkInitializationCompleted();
        Diag.Log("App.Initialize: completed");
    }
}
