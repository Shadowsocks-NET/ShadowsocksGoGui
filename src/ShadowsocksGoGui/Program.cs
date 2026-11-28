using System;
using Avalonia;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        StartupDiagnostics.Install();
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Diag.Exception("Fatal", ex);
            throw;
        }
        finally
        {
            Diag.Log("App stopped");
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
