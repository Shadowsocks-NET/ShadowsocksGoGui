using System;
using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace ShadowsocksGoGui.Services;

/// <summary>Well-known locations for user data, profiles, rule sets, subscriptions and logs.</summary>
public static class AppPaths
{
    private static readonly string DefaultDataRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShadowsocksGoGui");

    public static string DataRoot => _dataRootOverride ?? DefaultDataRoot;

    private static readonly Lock EnsureGate = new();

    internal static readonly FrozenSet<string> ReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    internal static readonly SearchValues<char> InvalidFileNameChars = BuildInvalidFileNameChars();

    private static string? _dataRootOverride;
    private static string? _ensuredRoot;

    private static SearchValues<char> BuildInvalidFileNameChars()
    {
        var set = new HashSet<char>(Path.GetInvalidFileNameChars());
        for (var c = '\0'; c < 0x20; c++)
            set.Add(c);
        foreach (var c in "<>:\"/\\|?*")
            set.Add(c);
        return SearchValues.Create([.. set]);
    }

    [SupportedOSPlatform("windows")]
    private static class WindowsSidCache
    {
        public static readonly SecurityIdentifier? CurrentUser = ReadCurrentUser();

        private static SecurityIdentifier? ReadCurrentUser()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return identity.User;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>Redirects every data path to a temporary root so storage tests never touch the real user profile.</summary>
    internal static void UseDataRootForTests(string? root)
    {
        lock (EnsureGate)
        {
            _dataRootOverride = root;
            _ensuredRoot = null;
        }
    }

    public static string ProfilesDir => Path.Combine(DataRoot, "profiles");
    public static string RulesDir => Path.Combine(DataRoot, "rules");
    public static string DomainRulesDir => Path.Combine(RulesDir, "domains");
    public static string PrefixRulesDir => Path.Combine(RulesDir, "prefixes");
    public static string GeoIpDir => Path.Combine(RulesDir, "geoip");
    public static string GeoIpDbFile => Path.Combine(GeoIpDir, "Country.mmdb");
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
        var root = DataRoot;
        string[] dirs = [root, ProfilesDir, RulesDir, DomainRulesDir, PrefixRulesDir, GeoIpDir, SubscriptionsDir, CoreDir, LogsDir, CoreLogsDir];
        var scheduleHarden = false;

        lock (EnsureGate)
        {
            var alreadyEnsured = string.Equals(_ensuredRoot, root, StringComparison.Ordinal);
            foreach (var dir in dirs)
            {
                if (!alreadyEnsured || !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                    RestrictDirectory(dir);
                }
            }
            if (!alreadyEnsured)
            {
                _ensuredRoot = root;
                scheduleHarden = _dataRootOverride is null;
            }
        }

        if (scheduleHarden)
        {
            var capturedDirs = new[] { ProfilesDir, SubscriptionsDir, RulesDir, LogsDir };
            var settingsFile = SettingsFile;
            _ = Task.Run(() => HardenExistingFiles(capturedDirs, settingsFile));
        }
    }

    /// <summary>
    /// Existing files keep the ACL they inherited when they were created. Apply the
    /// current-user-only rule to every secret-bearing file asynchronously once per process
    /// so startup never stalls on dozens of ACL syscalls.
    /// </summary>
    private static void HardenExistingFiles(string[] dirs, string settingsFile)
    {
        foreach (var dir in dirs)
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

        if (File.Exists(settingsFile))
            RestrictFile(settingsFile);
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

    [SupportedOSPlatform("windows")]
    private static void RestrictWindowsDirectory(string path)
    {
        try
        {
            if (WindowsSidCache.CurrentUser is not { } user)
                return;
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                user,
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
            if (WindowsSidCache.CurrentUser is not { } user)
                return;
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                user,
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
        var input = (name ?? "").AsSpan().Trim();
        if (input.IsEmpty)
            return "profile";

        char[]? rented = null;
        var buffer = input.Length <= 256
            ? stackalloc char[input.Length]
            : (rented = ArrayPool<char>.Shared.Rent(input.Length)).AsSpan(0, input.Length);
        try
        {
            for (var i = 0; i < input.Length; i++)
            {
                var c = input[i];
                buffer[i] = InvalidFileNameChars.Contains(c) ? '-' : c;
            }

            var cleaned = buffer.Trim().TrimEnd(". ");
            if (cleaned.Length > 120)
                cleaned = cleaned.Slice(0, 120).TrimEnd(". ");
            if (cleaned.IsEmpty)
                return "profile";

            var dot = cleaned.IndexOf('.');
            var stem = dot >= 0 ? cleaned.Slice(0, dot) : cleaned;
            var s = new string(cleaned);
            if (ReservedDeviceNames.Contains(stem.ToString()))
                return "_" + s;
            return s;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented);
        }
    }
}
