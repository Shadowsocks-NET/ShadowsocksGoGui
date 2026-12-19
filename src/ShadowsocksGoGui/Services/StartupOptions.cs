using System;
namespace ShadowsocksGoGui.Services;

/// <summary>Command-line switches used by the Windows startup registration.</summary>
public static class StartupOptions
{
    public static bool StartMinimized { get; private set; }

    public static void Parse(string[]? args)
    {
        StartMinimized = false;
        if (args is null)
            return;
        foreach (var arg in args)
        {
            if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase))
                StartMinimized = true;
        }
    }
}
