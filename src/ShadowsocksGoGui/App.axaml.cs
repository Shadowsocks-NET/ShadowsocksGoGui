using System;
using Avalonia;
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
                desktop.MainWindow = new MainWindow();
                desktop.Exit += (_, _) => AppHost.SaveCurrent();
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
