using System;
using System.IO;

namespace ShadowsocksGoGui.Services;

/// <summary>Well-known locations for user data, profiles, rule sets, subscriptions and logs.</summary>
public static class AppPaths
{
    public static string DataRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShadowsocksGoGui");

    public static string ProfilesDir => Path.Combine(DataRoot, "profiles");
    public static string RulesDir => Path.Combine(DataRoot, "rules");
    public static string DomainRulesDir => Path.Combine(RulesDir, "domains");
    public static string PrefixRulesDir => Path.Combine(RulesDir, "prefixes");
    public static string SubscriptionsDir => Path.Combine(DataRoot, "subscriptions");
    public static string CoreDir => Path.Combine(DataRoot, "core");
    public static string LogsDir => Path.Combine(DataRoot, "logs");
    public static string SettingsFile => Path.Combine(DataRoot, "settings.json");
    public static string RuleLibraryFile => Path.Combine(RulesDir, "library.json");
    public static string SubscriptionsFile => Path.Combine(SubscriptionsDir, "subscriptions.json");

    /// <summary>
    /// GUI diagnostics log, inside <see cref="LogsDir"/> so the "open log folder" buttons point at
    /// a folder that actually contains it.
    /// </summary>
    public static string GuiLogFile => Path.Combine(LogsDir, "gui.log");

    public static string CoreExecutableName =>
        OperatingSystem.IsWindows() ? "shadowsocks-go.exe" : "shadowsocks-go";

    public static string BundledCorePath => Path.Combine(CoreDir, CoreExecutableName);

    public static void EnsureCreated()
    {
        foreach (var dir in new[] { DataRoot, ProfilesDir, RulesDir, DomainRulesDir, PrefixRulesDir, SubscriptionsDir, CoreDir, LogsDir })
        {
            Directory.CreateDirectory(dir);
            RestrictDirectory(dir);
        }
    }

    /// <summary>
    /// Profiles and subscriptions contain server PSKs. The default Unix umask leaves the data
    /// directory world-readable, so keep it private to the current user.
    /// </summary>
    public static void RestrictDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch
        {
            // Best effort: an unmanaged filesystem (FAT, network share) may reject chmod.
        }
    }

    public static void RestrictFile(string path)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(path))
            return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch
        {
        }
    }

    public static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (Array.IndexOf(invalid, chars[i]) >= 0)
                chars[i] = '-';
        var s = new string(chars).Trim().TrimEnd('.');
        return s.Length == 0 ? "profile" : s;
    }
}
