using System;
using System.IO;
using Microsoft.Win32;

#pragma warning disable CA1416 // Every registry path is guarded by OperatingSystem.IsWindows() or IsSupported.

namespace ShadowsocksGoGui.Services;

/// <summary>
/// Per-user Windows startup registration. Only the portable single-file executable is supported,
/// so the registered command always points at the same binary that is currently running.
/// </summary>
public static class StartupService
{
    public const string ValueName = "ShadowsocksGoGui";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public static bool IsSupported => OperatingSystem.IsWindows() && PortableExePath.Length > 0;

    public static string PortableExePath
    {
        get
        {
            var path = Environment.ProcessPath ?? "";
            return Path.GetFileName(path).Equals("ShadowsocksGoGui.exe", StringComparison.OrdinalIgnoreCase)
                ? path
                : "";
        }
    }

    public static string BuildCommand(bool startMinimized)
    {
        var exe = PortableExePath;
        if (exe.Length == 0)
            return "";
        var command = $"\"{exe}\"";
        return startMinimized ? command + " --minimized" : command;
    }

    public static bool IsEnabled
    {
        get
        {
            if (!OperatingSystem.IsWindows())
                return false;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
                if (key?.GetValue(ValueName) is not string value || value.Length == 0)
                    return false;
                return !IsDisabledByStartupApproved();
            }
            catch
            {
                return false;
            }
        }
    }

    private static bool IsDisabledByStartupApproved()
    {
        try
        {
            using var approved = Registry.CurrentUser.OpenSubKey(StartupApprovedKeyPath, false);
            if (approved?.GetValue(ValueName) is byte[] { Length: > 0 } data)
            {
                // Windows encodes enabled entries with an even leading byte (0x02/0x06) and disabled with odd (0x03/0x07).
                return (data[0] & 1) != 0;
            }
        }
        catch
        {
        }
        return false;
    }

    private static void ClearStartupApprovedDisabled()
    {
        try
        {
            using var approved = Registry.CurrentUser.OpenSubKey(StartupApprovedKeyPath, true);
            approved?.DeleteValue(ValueName, false);
        }
        catch
        {
        }
    }

    public static string? RegisteredCommand
    {
        get
        {
            if (!OperatingSystem.IsWindows())
                return null;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
                return key?.GetValue(ValueName) as string;
            }
            catch
            {
                return null;
            }
        }
    }

    public static (bool Ok, string Error) SetEnabled(bool enabled, bool startMinimized)
    {
        if (!OperatingSystem.IsWindows())
            return (false, "Windows startup registration is only available on Windows.");
        if (enabled && PortableExePath.Length == 0)
            return (false, "Use the portable ShadowsocksGoGui.exe build to enable startup.");

        try
        {
            if (enabled)
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
                if (key is null)
                    return (false, "Unable to open the current-user Run registry key.");
                key.SetValue(ValueName, BuildCommand(startMinimized), RegistryValueKind.String);
                ClearStartupApprovedDisabled();
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
                if (key is not null && key.GetValue(ValueName) is not null)
                    key.DeleteValue(ValueName, false);
                ClearStartupApprovedDisabled();
            }
            return (true, "");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>Keeps the existing registration pointed at the current executable and argument set.</summary>
    public static void UpdateCommandIfEnabled(bool startMinimized)
    {
        if (!IsSupported || !IsEnabled)
            return;
        try
        {
            var command = BuildCommand(startMinimized);
            if (RegisteredCommand == command)
                return;
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            key?.SetValue(ValueName, command, RegistryValueKind.String);
        }
        catch
        {
        }
    }
}

#pragma warning restore CA1416
