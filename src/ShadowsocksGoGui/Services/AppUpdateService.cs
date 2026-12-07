using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ZstdSharp;

namespace ShadowsocksGoGui.Services;

/// <summary>GitHub release metadata for the GUI itself (not the shadowsocks-go core).</summary>
public sealed class AppUpdateRelease
{
    public string TagName { get; set; } = "";
    public string HtmlUrl { get; set; } = "";
    public string PublishedAt { get; set; } = "";
    public string? AssetName { get; set; }
    public string? AssetUrl { get; set; }
    public string? AssetDigest { get; set; }
    public long AssetSize { get; set; }
    public bool HasUpdate { get; set; }
}

public sealed class AppUpdateResult
{
    public bool Ok { get; init; }
    public string Message { get; init; } = "";
    public string StagedExePath { get; init; } = "";
}

/// <summary>
/// Checks the GUI's own GitHub releases and stages a new portable exe.
/// The running image is replaced by a detached PowerShell helper after the app exits.
/// </summary>
public static class AppUpdateService
{
    private const string Repo = "Shadowsocks-NET/ShadowsocksGoGui";
    private const string ExpectedExeName = "ShadowsocksGoGui.exe";
    private const string ReleasesUrl = "https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases";

    /// <summary>Upper bound for the downloaded archive; the real one is ~50 MB.</summary>
    private const long MaxArchiveBytes = 512L * 1024 * 1024;

    /// <summary>Upper bound for the extracted executable.</summary>
    private const long MaxExeBytes = 256L * 1024 * 1024;

    public static Version CurrentVersion { get; } = ReadCurrentVersion();

    public static string CurrentVersionText
    {
        get
        {
            var v = Normalize(CurrentVersion);
            return $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    public static string ReleasesPageUrl => ReleasesUrl;

    public static string? CurrentExecutablePath
    {
        get
        {
            try
            {
                return Environment.ProcessPath is { Length: > 0 } path ? Path.GetFullPath(path) : null;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>Previous executable kept by the updater next to the current exe.</summary>
    public static string? OldBackupPath
    {
        get
        {
            var path = CurrentExecutablePath;
            if (string.IsNullOrEmpty(path) ||
                !string.Equals(Path.GetFileName(path), ExpectedExeName, StringComparison.OrdinalIgnoreCase))
                return null;
            return path + ".old";
        }
    }

    /// <summary>
    /// Removes the previous-version backup after the new build has started successfully.
    /// The updater overwrites this same path on every update, so it never creates duplicate names.
    /// </summary>
    public static bool TryDeleteOldBackup(out string error)
    {
        error = "";
        var path = OldBackupPath;
        if (string.IsNullOrEmpty(path))
            return false;

        try
        {
            if (File.Exists(path))
                File.Delete(path);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>The portable single-file build can replace itself; dotnet-hosted debug runs cannot.</summary>
    public static bool CanSelfUpdate(out string reason)
    {
        reason = "";
        if (!OperatingSystem.IsWindows())
        {
            reason = "Automatic replacement is currently implemented for Windows only.";
            return false;
        }

        var path = CurrentExecutablePath;
        if (string.IsNullOrEmpty(path) ||
            !string.Equals(Path.GetFileName(path), ExpectedExeName, StringComparison.OrdinalIgnoreCase))
        {
            reason = "Self-update requires the ShadowsocksGoGui.exe portable build.";
            return false;
        }

        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir))
        {
            reason = "Cannot determine the application folder.";
            return false;
        }

        try
        {
            var probe = Path.Combine(dir, ".ssgogui-write-" + Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllText(probe, "probe");
            File.Delete(probe);
        }
        catch
        {
            reason = "The application folder is not writable. Move the exe to a writable folder first.";
            return false;
        }

        return true;
    }

    public static async Task<AppUpdateRelease?> CheckLatestReleaseAsync(CancellationToken ct = default)
    {
        try
        {
            using var http = CreateHttpClient(TimeSpan.FromSeconds(20));
            var json = await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var release = new AppUpdateRelease
            {
                TagName = root.GetProperty("tag_name").GetString() ?? "",
                HtmlUrl = root.GetProperty("html_url").GetString() ?? "",
                PublishedAt = root.TryGetProperty("published_at", out var p) ? p.GetString() ?? "" : "",
            };

            var assets = new List<(string Name, string Url, string? Digest, long Size)>();
            if (root.TryGetProperty("assets", out var arr))
            {
                foreach (var a in arr.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                    var digest = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String
                        ? d.GetString()
                        : null;
                    var size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var value) ? value : 0;
                    assets.Add((name, url, digest, size));
                }
            }

            var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
            var suffix = $"-windows-{arch}.tar.zst";
            var match = assets.FirstOrDefault(a => a.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            if (match.Name.Length == 0)
            {
                match = assets.FirstOrDefault(a => a.Name.Contains("-windows-", StringComparison.OrdinalIgnoreCase) &&
                                                    a.Name.EndsWith(".tar.zst", StringComparison.OrdinalIgnoreCase));
            }
            if (match.Name.Length > 0)
            {
                release.AssetName = match.Name;
                release.AssetUrl = match.Url;
                release.AssetDigest = match.Digest;
                release.AssetSize = match.Size;
            }

            var latest = ParseVersion(release.TagName);
            release.HasUpdate = latest is not null && Normalize(latest) > Normalize(CurrentVersion);
            return release;
        }
        catch (Exception ex)
        {
            Diag.Exception("AppUpdateService.CheckLatestRelease", ex);
            return null;
        }
    }

    /// <summary>Downloads, verifies and extracts the portable exe into a staging folder.</summary>
    public static async Task<AppUpdateResult> DownloadAsync(
        AppUpdateRelease release,
        IProgress<(long Received, long Total)>? progress = null,
        CancellationToken ct = default)
    {
        if (release.AssetUrl is not { Length: > 0 })
            return new AppUpdateResult { Ok = false, Message = "No Windows x64 asset was found in the latest release." };

        var stagingDir = Path.Combine(Path.GetTempPath(), "ShadowsocksGoGui-update", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        var archivePath = Path.Combine(stagingDir, "app.tar.zst");

        try
        {
            using (var http = CreateHttpClient(TimeSpan.FromMinutes(10)))
            {
                using var response = await http.GetAsync(release.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? release.AssetSize;
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var target = File.Create(archivePath);
                var buffer = new byte[81920];
                long received = 0;
                while (true)
                {
                    var read = await source.ReadAsync(buffer.AsMemory(), ct);
                    if (read == 0)
                        break;
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                    received += read;
                    progress?.Report((received, total));
                }
            }

            if (release.AssetSize > 0)
            {
                var downloaded = new FileInfo(archivePath).Length;
                if (downloaded != release.AssetSize)
                    return Fail(stagingDir, $"Downloaded size mismatch ({downloaded} != {release.AssetSize}).");
            }

            if (!await VerifyArchiveAsync(release, archivePath, ct))
                return Fail(stagingDir, "SHA-256 verification failed.");

            var staged = await ExtractExecutableAsync(archivePath, stagingDir, ct);
            if (staged is null)
                return Fail(stagingDir, "The archive did not contain ShadowsocksGoGui.exe.");

            try
            {
                File.Delete(archivePath);
            }
            catch
            {
            }

            return new AppUpdateResult
            {
                Ok = true,
                Message = "Ready to install.",
                StagedExePath = staged,
            };
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(stagingDir);
            throw;
        }
        catch (Exception ex)
        {
            Diag.Exception("AppUpdateService.Download", ex);
            return Fail(stagingDir, ex.Message);
        }
    }

    /// <summary>
    /// Starts a detached helper. It waits for this process to exit, backs up the old exe,
    /// installs the staged exe and launches it again. Returns false if the helper cannot start.
    /// </summary>
    public static bool StartUpdater(string stagedExePath, out string error)
    {
        error = "";
        if (!File.Exists(stagedExePath))
        {
            error = "The staged executable is missing.";
            return false;
        }

        if (!CanSelfUpdate(out var reason))
        {
            error = reason;
            return false;
        }

        var target = CurrentExecutablePath!;
        var stagingDir = Path.GetDirectoryName(stagedExePath);
        if (string.IsNullOrEmpty(stagingDir))
        {
            error = "Invalid staging folder.";
            return false;
        }

        var scriptPath = Path.Combine(stagingDir, "apply-update.ps1");
        try
        {
            File.WriteAllText(scriptPath, UpdaterScript, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        var powershell = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(powershell))
            powershell = "powershell.exe";

        try
        {
            var psi = new ProcessStartInfo(powershell)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = stagingDir,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(scriptPath);
            psi.ArgumentList.Add("-ParentPid");
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            psi.ArgumentList.Add("-Target");
            psi.ArgumentList.Add(target);
            psi.ArgumentList.Add("-NewExe");
            psi.ArgumentList.Add(stagedExePath);

            var process = Process.Start(psi);
            if (process is null)
            {
                error = "Failed to start the update helper.";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static HttpClient CreateHttpClient(TimeSpan timeout)
    {
        // Explicit proxy before the first request; see CoreWebProxy for why the ambient
        // system proxy cannot be relied on.
        var http = new HttpClient(new HttpClientHandler { Proxy = CoreWebProxy.Instance }) { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ShadowsocksGoGui/" + CurrentVersionText);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    /// <summary>
    /// Verifies the downloaded archive. Prefers the per-asset digest GitHub exposes; for releases
    /// that predate that field it falls back to the SHA256SUMS.txt published by the release workflow.
    /// </summary>
    private static async Task<bool> VerifyArchiveAsync(AppUpdateRelease release, string archivePath,
        CancellationToken ct)
    {
        var actual = await ComputeSha256Async(archivePath, ct);

        if (release.AssetDigest is { Length: > 0 } digest)
        {
            var expected = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                ? digest["sha256:".Length..]
                : digest;
            if (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                return true;
            Diag.Log("AppUpdateService: digest mismatch");
            return false;
        }

        if (release.AssetName is { Length: > 0 } assetName && release.TagName is { Length: > 0 } tag)
        {
            var sums = await TryGetChecksumsAsync(tag, ct);
            if (sums is { Count: > 0 })
            {
                if (sums.TryGetValue(assetName, out var expected) &&
                    string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    return true;
                Diag.Log($"AppUpdateService: SHA-256 for '{assetName}' missing or mismatched");
                return false;
            }
        }

        Diag.Log("AppUpdateService: no digest or checksum available for this asset, refusing to install");
        return false;
    }

    private static async Task<Dictionary<string, string>?> TryGetChecksumsAsync(string tag, CancellationToken ct)
    {
        var url = $"https://github.com/{Repo}/releases/download/{Uri.EscapeDataString(tag)}/SHA256SUMS.txt";
        try
        {
            using var http = CreateHttpClient(TimeSpan.FromSeconds(20));
            var text = await http.GetStringAsync(url, ct);
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in text.Split('\n'))
            {
                var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2)
                    continue;
                map[parts[1].TrimStart('*').Trim()] = parts[0];
            }
            return map;
        }
        catch (Exception ex)
        {
            Diag.Exception("AppUpdateService.TryGetChecksums", ex);
            return null;
        }
    }

    private static async Task<string?> ExtractExecutableAsync(string archivePath, string stagingDir, CancellationToken ct)
    {
        var tarPath = Path.Combine(stagingDir, "app.tar");
        await using (var compressed = File.OpenRead(archivePath))
        await using (var decompressor = new DecompressionStream(compressed))
        await using (var tarStream = File.Create(tarPath))
        {
            // A few KB of zstd can expand into gigabytes; never trust the expanded size.
            await AtomicFile.CopyAsync(decompressor, tarStream, MaxArchiveBytes, ct);
        }

        string? staged = null;
        await using (var tar = File.OpenRead(tarPath))
        using (var reader = new TarReader(tar))
        {
            TarEntry? entry;
            while ((entry = await reader.GetNextEntryAsync(copyData: false, ct)) is not null)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                    continue;
                if (!string.Equals(Path.GetFileName(entry.Name), ExpectedExeName, StringComparison.OrdinalIgnoreCase))
                    continue;

                staged = Path.Combine(stagingDir, ExpectedExeName);
                await using var output = File.Create(staged);
                if (entry.DataStream is not null)
                    await AtomicFile.CopyAsync(entry.DataStream, output, MaxExeBytes, ct);
                break;
            }
        }

        try
        {
            File.Delete(tarPath);
        }
        catch
        {
        }

        return staged is { Length: > 0 } && new FileInfo(staged).Length > 0 ? staged : null;
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static AppUpdateResult Fail(string stagingDir, string message)
    {
        TryDeleteDirectory(stagingDir);
        return new AppUpdateResult { Ok = false, Message = message };
    }

    private static void TryDeleteDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); } catch { }
    }

    private static Version ReadCurrentVersion()
    {
        try
        {
            var info = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var parsed = ParseVersion(info);
            if (parsed is not null)
                return parsed;

            var version = Assembly.GetExecutingAssembly().GetName().Version;
            return version ?? new Version(0, 0, 0, 0);
        }
        catch
        {
            return new Version(0, 0, 0, 0);
        }
    }

    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var match = VersionPattern.Match(text);
        if (!match.Success)
            return null;

        return new Version(Part(match, 1), Part(match, 2), Part(match, 3), Part(match, 4));

        static int Part(Match m, int group) =>
            m.Groups[group].Success
                ? int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture)
                : 0;
    }

    /// <summary>
    /// True when <paramref name="candidate"/> is newer than <paramref name="current"/>.
    /// Both sides may be arbitrary strings ("v1.3.0", "shadowsocks-go v1.15.2").
    /// </summary>
    public static bool IsNewer(string? candidate, string? current)
    {
        var latest = ParseVersion(candidate);
        if (latest is null)
            return false;

        var installed = ParseVersion(current);
        if (installed is null)
        {
            // Unknown installed version: keep the previous behaviour instead of nagging forever.
            return !string.Equals(candidate?.Trim().TrimStart('v', 'V'), current?.Trim(),
                StringComparison.OrdinalIgnoreCase);
        }

        return Normalize(latest) > Normalize(installed);
    }

    private static readonly Regex VersionPattern = new(@"(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static Version Normalize(Version v) =>
        new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    private const string UpdaterScript = """
param(
    [Parameter(Mandatory = $true)][int]$ParentPid,
    [Parameter(Mandatory = $true)][string]$Target,
    [Parameter(Mandatory = $true)][string]$NewExe
)

$ErrorActionPreference = 'Stop'
$LogPath = Join-Path (Split-Path -Parent $NewExe) 'update.log'

function Write-UpdateLog([string]$Message) {
    try {
        Add-Content -LiteralPath $LogPath -Value ('{0:o} {1}' -f (Get-Date), $Message)
    } catch { }
}

try {
    Write-UpdateLog "waiting for parent pid $ParentPid"
    while ($true) {
        $parent = Get-Process -Id $ParentPid -ErrorAction SilentlyContinue
        if ($null -eq $parent) { break }
        Start-Sleep -Milliseconds 400
    }
    Start-Sleep -Milliseconds 800

    $Backup = "$Target.old"
    if (Test-Path -LiteralPath $Backup) {
        Remove-Item -LiteralPath $Backup -Force -ErrorAction SilentlyContinue
    }

    Write-UpdateLog 'backing up current executable'
    Copy-Item -LiteralPath $Target -Destination $Backup -Force

    $copied = $false
    for ($i = 0; $i -lt 30; $i++) {
        try {
            Copy-Item -LiteralPath $NewExe -Destination $Target -Force
            $copied = $true
            break
        } catch {
            Start-Sleep -Milliseconds 500
        }
    }
    if (-not $copied) { throw 'Could not replace the executable after 30 attempts.' }

    Write-UpdateLog 'executable replaced; starting new version'
    Start-Process -FilePath $Target -WorkingDirectory (Split-Path -Parent $Target)
    Write-UpdateLog 'new version started'
} catch {
    Write-UpdateLog ("ERROR: " + $_.Exception.Message)
    try {
        if (Test-Path -LiteralPath $Backup) {
            Copy-Item -LiteralPath $Backup -Destination $Target -Force
        }
        if (Test-Path -LiteralPath $Target) {
            Start-Process -FilePath $Target -WorkingDirectory (Split-Path -Parent $Target)
        }
    } catch {
        Write-UpdateLog ("RESTORE ERROR: " + $_.Exception.Message)
    }
} finally {
    Start-Sleep -Milliseconds 1200
    try { Remove-Item -LiteralPath $NewExe -Force -ErrorAction SilentlyContinue } catch { }
    try { Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue } catch { }
}
""";
}
