using System;
using Avalonia;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        StartupOptions.Parse(args);

        try
        {
            if (!SingleInstanceService.TryAcquire())
            {
                if (!SingleInstanceService.NotifyExistingInstance())
                    Diag.Log("SingleInstance: existing instance could not be activated");
                return;
            }

            StartupDiagnostics.Install();
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Diag.Exception("Fatal", ex);
            throw;
        }
        finally
        {
            SingleInstanceService.Release();
            Diag.Log("App stopped");
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
