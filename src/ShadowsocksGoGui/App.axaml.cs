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

                var closing = false;
                void OnActivationRequested(object? _, EventArgs __)
                {
                    if (closing)
                        return;
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (!closing)
                            window.ShowFromTray();
                    });
                }

                SingleInstanceService.ActivationRequested += OnActivationRequested;
                SingleInstanceService.StartListening();
                if ((StartupOptions.StartMinimized || AppHost.Settings.StartMinimized) && window.CanHideToTray)
                {
                    Diag.Log("App.Initialize: startup minimized to tray");
                    window.ShowInTaskbar = false;
                    window.WindowState = WindowState.Minimized;
                }
                desktop.ShutdownRequested += (_, _) =>
                {
                    closing = true;
                    window.PrepareForOsShutdown();
                };
                window.Closed += (_, _) =>
                {
                    closing = true;
                    SingleInstanceService.ActivationRequested -= OnActivationRequested;
                    desktop.Shutdown();
                };
                desktop.Exit += (_, _) =>
                {
                    closing = true;
                    SingleInstanceService.ActivationRequested -= OnActivationRequested;
                    // Last chance to persist state. The core was already stopped asynchronously
                    // by MainWindow.ShutdownAsync; never block here, the UI thread is leaving.
                    try { window.FlushEditorsOnExit(); } catch (Exception ex) { Diag.Exception("App.Exit.FlushEditors", ex); }
                    try { AppHost.SaveCurrent(); } catch (Exception ex) { Diag.Exception("App.Exit.Save", ex); }
                    try { AppSettingsStore.Flush(); } catch (Exception ex) { Diag.Exception("App.Exit.Settings", ex); }
                    try { AppHost.Core.KillIfRunning(); } catch (Exception ex) { Diag.Exception("App.Exit.Kill", ex); }
                    try { AppHost.Core.Dispose(); } catch (Exception ex) { Diag.Exception("App.Exit.CoreDispose", ex); }
                    try { SystemProxyService.Disable(); } catch (Exception ex) { Diag.Exception("App.Exit.SystemProxy", ex); }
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
