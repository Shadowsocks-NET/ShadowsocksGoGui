using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ShadowsocksGoGui.Services;

/// <summary>Well-known locations for user data, profiles, rule sets, subscriptions and logs.</summary>
public static class AppPaths
{
    private static readonly string DefaultDataRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShadowsocksGoGui");

    public static string DataRoot => _dataRootOverride ?? DefaultDataRoot;

    private static string? _dataRootOverride;

    /// <summary>Redirects every data path to a temporary root so storage tests never touch the real user profile.</summary>
    internal static void UseDataRootForTests(string? root)
    {
        _dataRootOverride = root;
        _hardened = false;
    }

    public static string ProfilesDir => Path.Combine(DataRoot, "profiles");
    public static string RulesDir => Path.Combine(DataRoot, "rules");
    public static string DomainRulesDir => Path.Combine(RulesDir, "domains");
    public static string PrefixRulesDir => Path.Combine(RulesDir, "prefixes");
    public static string SubscriptionsDir => Path.Combine(DataRoot, "subscriptions");
    public static string CoreDir => Path.Combine(DataRoot, "core");
    public static string LogsDir => Path.Combine(DataRoot, "logs");

    /// <summary>Daily rolling files with the core's own stdout/stderr, one pair per day.</summary>
    public static string CoreLogsDir => Path.Combine(LogsDir, "core");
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
        foreach (var dir in new[] { DataRoot, ProfilesDir, RulesDir, DomainRulesDir, PrefixRulesDir, SubscriptionsDir, CoreDir, LogsDir, CoreLogsDir })
        {
            Directory.CreateDirectory(dir);
            RestrictDirectory(dir);
        }
        if (!_hardened)
        {
            _hardened = true;
            HardenExistingFiles();
        }
    }

    private static bool _hardened;

    /// <summary>
    /// Existing files keep the ACL they inherited when they were created. Apply the
    /// current-user-only rule to every secret-bearing file once per process. Core
    /// binaries are excluded so Unix execute bits are not stripped.
    /// </summary>
    private static void HardenExistingFiles()
    {
        foreach (var dir in new[] { ProfilesDir, SubscriptionsDir, RulesDir })
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    RestrictFile(file);
            }
            catch
            {
            }
        }

        if (File.Exists(SettingsFile))
            RestrictFile(SettingsFile);
        if (File.Exists(RuleLibraryFile))
            RestrictFile(RuleLibraryFile);
    }

    /// <summary>
    /// Profiles and subscriptions contain server PSKs. The default Unix umask leaves the data
    /// directory world-readable, so keep it private to the current user.
    /// </summary>
    public static void RestrictDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            RestrictWindowsDirectory(path);
            return;
        }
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
        if (OperatingSystem.IsWindows())
        {
            if (File.Exists(path))
                RestrictWindowsFile(path);
            return;
        }
        if (!File.Exists(path))
            return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch
        {
        }
    }

    // Remove inherited ACEs (e.g. "Users: read") and grant only the current account.
    // This matters on Windows because the file otherwise inherits the profile's ACL and
    // any backup/roaming agent running as the same user can read the PSKs.
    [SupportedOSPlatform("windows")]
    private static void RestrictWindowsDirectory(string path)
    {
        try
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User!,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            new DirectoryInfo(path).SetAccessControl(security);
        }
        catch
        {
            // Non-NTFS volumes and redirected profiles may reject ACL changes.
        }
    }

    [SupportedOSPlatform("windows")]
    private static void RestrictWindowsFile(string path)
    {
        try
        {
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User!,
                FileSystemRights.FullControl,
                AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(security);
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
