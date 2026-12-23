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
    public bool IsPrerelease { get; set; }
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

/// <summary>Update failure whose message is short enough to show directly in the UI.</summary>
public sealed class AppUpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Checks the GUI's own GitHub releases and stages a new portable build (exe plus side-by-side native libraries).
/// The running files are replaced by a detached PowerShell helper after the app exits.
/// </summary>
public static partial class AppUpdateService
{
    public const string ChannelStable = "stable";
    public const string ChannelBeta = "beta";
    public static IReadOnlyList<string> Channels { get; } = [ChannelStable, ChannelBeta];

    private const string Repo = "Shadowsocks-NET/ShadowsocksGoGui";
    private const string ExpectedExeName = "ShadowsocksGoGui.exe";
    private const string BackupDirName = "ShadowsocksGoGui.old";
    private const string SwapDirName = "ShadowsocksGoGui.new";
    private const string ReleasesUrl = "https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases";
    private const string GitHubAccept = "application/vnd.github+json";

    /// <summary>Upper bound for the downloaded archive; portable packages are ~30-50 MB raw and ~12-25 MB compressed.</summary>
    private const long MaxArchiveBytes = 512L * 1024 * 1024;

    /// <summary>Upper bound for any single extracted file.</summary>
    private const long MaxExtractedFileBytes = 256L * 1024 * 1024;

    /// <summary>Upper bound for the total extracted payload size.</summary>
    private const long MaxExtractedTotalBytes = 384L * 1024 * 1024;

    /// <summary>Upper bound for the number of files in a portable package.</summary>
    private const int MaxExtractedFileCount = 64;

    [GeneratedRegex(@"(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:-([0-9A-Za-z.-]+))?", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPatternRegex();

    [GeneratedRegex(@"/releases/tag/([^""'?#<>\s/]+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AtomTagRegex();

    public static Version CurrentVersion { get; } = ReadCurrentVersion();

    public static string CurrentVersionFull { get; } = ReadCurrentVersionFull();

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

    /// <summary>Legacy single-file executable backup kept next to the current exe by older updaters.</summary>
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

    /// <summary>Previous portable build backup directory kept by the updater next to the current exe.</summary>
    public static string? OldBackupDirectoryPath
    {
        get
        {
            var path = CurrentExecutablePath;
            if (string.IsNullOrEmpty(path) ||
                !string.Equals(Path.GetFileName(path), ExpectedExeName, StringComparison.OrdinalIgnoreCase))
                return null;
            var dir = Path.GetDirectoryName(path);
            return string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, BackupDirName);
        }
    }

    public static bool HasOldBackup =>
        (OldBackupPath is { Length: > 0 } legacyFile && File.Exists(legacyFile)) ||
        (OldBackupDirectoryPath is { Length: > 0 } backupDir && Directory.Exists(backupDir));

    /// <summary>
    /// Removes the previous-version backup after the new build has started successfully.
    /// The updater overwrites these same backup paths on every update, so it never creates duplicate names.
    /// </summary>
    public static bool TryDeleteOldBackup(out string error)
    {
        error = "";
        var path = CurrentExecutablePath;
        if (string.IsNullOrEmpty(path) ||
            !string.Equals(Path.GetFileName(path), ExpectedExeName, StringComparison.OrdinalIgnoreCase))
            return false;

        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir))
            return false;

        return TryDeleteOldBackupsInDirectory(dir, out error);
    }

    internal static bool TryDeleteOldBackupsInDirectory(string appDirectory, out string error)
    {
        error = "";
        if (string.IsNullOrEmpty(appDirectory))
            return false;

        var legacyFile = Path.Combine(appDirectory, ExpectedExeName + ".old");
        var backupDir = Path.Combine(appDirectory, BackupDirName);
        var errors = new List<string>();

        if (File.Exists(legacyFile))
        {
            try { File.Delete(legacyFile); }
            catch (Exception ex) { errors.Add(ex.Message); }
        }

        if (Directory.Exists(backupDir))
        {
            try { Directory.Delete(backupDir, recursive: true); }
            catch (Exception ex) { errors.Add(ex.Message); }
        }

        if (errors.Count > 0)
        {
            error = string.Join("; ", errors);
            return false;
        }
        return true;
    }

    /// <summary>The portable build can replace itself; dotnet-hosted debug runs cannot.</summary>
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

    public static Task<AppUpdateRelease> CheckLatestReleaseAsync(CancellationToken ct = default) =>
        CheckLatestReleaseAsync(ChannelStable, ct);

    public static async Task<AppUpdateRelease> CheckLatestReleaseAsync(string channel, CancellationToken ct = default)
    {
        var includePrerelease = string.Equals(channel, ChannelBeta, StringComparison.OrdinalIgnoreCase);
        var apiUrl = includePrerelease
            ? $"https://api.github.com/repos/{Repo}/releases?per_page=20"
            : $"https://api.github.com/repos/{Repo}/releases/latest";
        Exception apiError;
        try
        {
            var json = await SafeHttp.GetStringAsync(apiUrl, ct, timeout: TimeSpan.FromSeconds(20), accept: GitHubAccept);
            if (includePrerelease)
            {
                var found = ParseLatestFromReleasesListJson(json, includePrerelease: true);
                if (found is not null)
                    return found;
                throw new InvalidDataException("No published release was found on GitHub.");
            }
            return ParseReleaseJson(json);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Diag.Exception("AppUpdateService.CheckLatestRelease", ex);
            apiError = ex;
        }

        // api.github.com is blocked or rate-limited on some networks while github.com
        // (where the release assets live) still works. For stable, /releases/latest redirects
        // to the tag; for beta, releases.atom lists both stable and pre-release tags.
        try
        {
            return includePrerelease
                ? await CheckLatestPrereleaseFromAtomAsync(ct)
                : await CheckLatestReleaseFromWebAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception webError)
        {
            Diag.Exception("AppUpdateService.CheckLatestReleaseWeb", webError);
            throw new AppUpdateException(
                $"API: {SafeHttp.RootMessage(apiError)} | github.com: {SafeHttp.RootMessage(webError)}",
                new AggregateException(apiError, webError));
        }
    }

    internal static AppUpdateRelease? ParseLatestFromReleasesListJson(string json, bool includePrerelease)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return null;

        AppUpdateRelease? best = null;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            if (item.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                continue;
            var isPre = item.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True;
            if (isPre && !includePrerelease)
                continue;

            var candidate = ParseReleaseElement(item);
            if (candidate.TagName.Length == 0)
                continue;
            if (best is null || IsNewer(candidate.TagName, best.TagName))
                best = candidate;
        }

        return best;
    }

    private static AppUpdateRelease ParseReleaseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return ParseReleaseElement(doc.RootElement);
    }

    private static AppUpdateRelease ParseReleaseElement(JsonElement root)
    {
        var release = new AppUpdateRelease
        {
            TagName = root.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "",
            HtmlUrl = root.TryGetProperty("html_url", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() ?? "" : "",
            PublishedAt = root.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "",
            IsPrerelease = root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True,
        };

        var assets = new List<(string Name, string Url, string? Digest, long Size)>();
        if (root.TryGetProperty("assets", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in arr.EnumerateArray())
            {
                if (a.ValueKind != JsonValueKind.Object)
                    continue;
                var name = a.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                var url = a.TryGetProperty("browser_download_url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() ?? "" : "";
                var digest = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String
                    ? d.GetString()
                    : null;
                var size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var value) ? value : 0;
                assets.Add((name, url, digest, size));
            }
        }

        SelectWindowsAsset(release, assets);
        SetHasUpdate(release);
        return release;
    }

    internal static void SelectWindowsAsset(
        AppUpdateRelease release,
        List<(string Name, string Url, string? Digest, long Size)> assets,
        Architecture? processArchitecture = null)
    {
        var arch = (processArchitecture ?? RuntimeInformation.ProcessArchitecture) == Architecture.Arm64
            ? "arm64"
            : "x64";
        var suffix = $"-windows-{arch}-portable.tar.zst";
        var match = assets.FirstOrDefault(a => a.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        // Windows ARM64 can emulate x64 binaries, but x64 cannot run ARM64 binaries.
        if (string.IsNullOrEmpty(match.Name) && arch == "arm64")
        {
            match = assets.FirstOrDefault(a =>
                a.Name.EndsWith("-windows-x64-portable.tar.zst", StringComparison.OrdinalIgnoreCase));
        }
        if (string.IsNullOrEmpty(match.Name))
            return;

        release.AssetName = match.Name;
        release.AssetUrl = match.Url;
        release.AssetDigest = match.Digest;
        release.AssetSize = match.Size;
    }

    private static void SetHasUpdate(AppUpdateRelease release)
    {
        release.HasUpdate = IsNewer(release.TagName, CurrentVersionFull);
    }

    private static async Task<AppUpdateRelease> CheckLatestReleaseFromWebAsync(CancellationToken ct)
    {
        const string url = $"https://github.com/{Repo}/releases/latest";
        var resolvedUri = await SafeHttp.ResolveRedirectAsync(
            url,
            static uri => ParseTagFromReleasePageUrl(uri.ToString()) is not null,
            ct,
            TimeSpan.FromSeconds(20));
        var tag = ParseTagFromReleasePageUrl(resolvedUri.ToString());
        if (tag is null)
            throw new HttpRequestException("Could not read the latest release tag from GitHub.");

        return BuildReleaseFromTag(tag, isPrerelease: IsPrereleaseTag(tag));
    }

    private static async Task<AppUpdateRelease> CheckLatestPrereleaseFromAtomAsync(CancellationToken ct)
    {
        const string feedUrl = $"https://github.com/{Repo}/releases.atom";
        var xml = await SafeHttp.GetStringAsync(feedUrl, ct, timeout: TimeSpan.FromSeconds(20));
        var tags = ParseTagsFromAtom(xml);
        string? best = null;
        foreach (var tag in tags)
        {
            if (best is null || IsNewer(tag, best))
                best = tag;
        }
        if (best is null)
            throw new HttpRequestException("Could not read any release tag from GitHub Atom feed.");

        return BuildReleaseFromTag(best, isPrerelease: IsPrereleaseTag(best));
    }

    internal static List<string> ParseTagsFromAtom(string? xml)
    {
        var tags = new List<string>();
        if (string.IsNullOrWhiteSpace(xml))
            return tags;

        foreach (Match match in AtomTagRegex().Matches(xml))
        {
            var tag = Uri.UnescapeDataString(match.Groups[1].Value).Trim();
            if (tag.Length > 0 && !tags.Contains(tag, StringComparer.Ordinal))
                tags.Add(tag);
        }
        return tags;
    }

    private static AppUpdateRelease BuildReleaseFromTag(string tag, bool isPrerelease)
    {
        var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var assetName = $"ShadowsocksGoGui-{tag}-windows-{arch}-portable.tar.zst";
        var release = new AppUpdateRelease
        {
            TagName = tag,
            HtmlUrl = $"https://github.com/{Repo}/releases/tag/{Uri.EscapeDataString(tag)}",
            IsPrerelease = isPrerelease,
            AssetName = assetName,
            // Asset names are deterministic (release workflow); null digest makes the
            // installer verify against the release's SHA256SUMS.txt instead.
            AssetUrl = $"https://github.com/{Repo}/releases/download/{Uri.EscapeDataString(tag)}/{assetName}",
        };
        SetHasUpdate(release);
        return release;
    }

    internal static bool IsPrereleaseTag(string? tag) =>
        TryParseSemVer(tag, out _, out var pre) && pre.Length > 0;

    /// <summary>Extracts "v1.5.1" from "https://github.com/.../releases/tag/v1.5.1".</summary>
    public static string? ParseTagFromReleasePageUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;

        const string marker = "/releases/tag/";
        var path = uri.AbsolutePath;
        var index = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
            return null;

        var tag = Uri.UnescapeDataString(path[(index + marker.Length)..]).Trim('/');
        return tag.Length > 0 && !tag.Contains('/') ? tag : null;
    }

    /// <summary>Downloads, verifies (single-pass inline SHA-256) and extracts the portable exe into a staging folder.</summary>
    public static async Task<AppUpdateResult> DownloadAsync(
        AppUpdateRelease release,
        IProgress<(long Received, long Total)>? progress = null,
        CancellationToken ct = default)
    {
        if (release.AssetUrl is not { Length: > 0 })
        {
            var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
            return new AppUpdateResult { Ok = false, Message = $"No Windows {arch} asset was found in the latest release." };
        }

        var stagingDir = Path.Combine(Path.GetTempPath(), "ShadowsocksGoGui-update", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        AppPaths.RestrictDirectory(stagingDir);
        var archivePath = Path.Combine(stagingDir, "app.tar.zst");

        // Extract directly into the swap folder next to the running exe when writable,
        // so the updater performs an in-place same-volume rename with zero extra file copy.
        string? inPlacePayloadDir = null;
        if (CanSelfUpdate(out _) &&
            CurrentExecutablePath is { Length: > 0 } exePath &&
            Path.GetDirectoryName(exePath) is { Length: > 0 } appDir)
        {
            inPlacePayloadDir = Path.Combine(appDir, SwapDirName);
        }

        try
        {
            long downloaded;
            string actualSha256;
            using (var response = await SafeHttp.SendAsync(
                       release.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct, TimeSpan.FromMinutes(10)))
            {
                if (response.Content.Headers.ContentLength is > MaxArchiveBytes)
                    return Fail(stagingDir, inPlacePayloadDir, $"Archive exceeds the {MaxArchiveBytes / (1024 * 1024)} MB limit.");
                var total = response.Content.Headers.ContentLength ?? release.AssetSize;
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var target = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
                (downloaded, actualSha256) = await AtomicFile.CopyAndHashSha256Async(source, target, MaxArchiveBytes, total, progress, ct);
            }

            if (release.AssetSize > 0 && downloaded != release.AssetSize)
                return Fail(stagingDir, inPlacePayloadDir, $"Downloaded size mismatch ({downloaded} != {release.AssetSize}).");

            if (!await VerifyArchiveDigestAsync(release, actualSha256, ct))
                return Fail(stagingDir, inPlacePayloadDir, "SHA-256 verification failed.");

            var payloadDir = inPlacePayloadDir ?? Path.Combine(stagingDir, "payload");
            if (Directory.Exists(payloadDir))
                Directory.Delete(payloadDir, recursive: true);

            var staged = await ExtractPackageToDirectoryAsync(archivePath, payloadDir, ct);
            if (staged is null)
                return Fail(stagingDir, inPlacePayloadDir, "The archive did not contain ShadowsocksGoGui.exe.");

            try { File.Delete(archivePath); } catch { }
            if (inPlacePayloadDir is not null)
                TryDeleteDirectory(stagingDir);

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
            if (inPlacePayloadDir is not null)
                TryDeleteDirectory(inPlacePayloadDir);
            throw;
        }
        catch (Exception ex)
        {
            Diag.Exception("AppUpdateService.Download", ex);
            return Fail(stagingDir, inPlacePayloadDir, ex.Message);
        }
    }

    /// <summary>
    /// Starts a detached helper. It waits for this process to exit, backs up the old files,
    /// installs the staged portable package and launches it again. Returns false if the helper cannot start.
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
        var payloadDir = Path.GetDirectoryName(stagedExePath);
        if (string.IsNullOrEmpty(payloadDir))
        {
            error = "Invalid staging folder.";
            return false;
        }

        string stagingDir;
        var createdTempStaging = false;
        if (string.Equals(Path.GetFileName(payloadDir), "payload", StringComparison.OrdinalIgnoreCase) &&
            Path.GetDirectoryName(payloadDir) is { Length: > 0 } parentStaging)
        {
            stagingDir = parentStaging;
        }
        else
        {
            stagingDir = Path.Combine(Path.GetTempPath(), "ShadowsocksGoGui-update", Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(stagingDir);
                AppPaths.RestrictDirectory(stagingDir);
                createdTempStaging = true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        var scriptPath = Path.Combine(stagingDir, "apply-update.ps1");
        try
        {
            File.WriteAllText(scriptPath, UpdaterScript, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            if (createdTempStaging)
                TryDeleteDirectory(stagingDir);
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
            psi.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("-Target");
            psi.ArgumentList.Add(target);
            psi.ArgumentList.Add("-PayloadDir");
            psi.ArgumentList.Add(payloadDir);
            psi.ArgumentList.Add("-StagingDir");
            psi.ArgumentList.Add(stagingDir);

            using var process = Process.Start(psi);
            if (process is null)
            {
                if (createdTempStaging)
                    TryDeleteDirectory(stagingDir);
                error = "Failed to start the update helper.";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            if (createdTempStaging)
                TryDeleteDirectory(stagingDir);
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Verifies the downloaded archive using the inline SHA-256 computed during download.
    /// Prefers the per-asset digest GitHub exposes; falls back to SHA256SUMS.txt otherwise.
    /// </summary>
    private static async Task<bool> VerifyArchiveDigestAsync(AppUpdateRelease release, string actualSha256, CancellationToken ct)
    {
        if (release.AssetDigest is { Length: > 0 } digest)
        {
            if (AtomicFile.MatchesSha256(actualSha256, digest))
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
                    AtomicFile.MatchesSha256(actualSha256, expected))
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
            var text = await SafeHttp.GetStringAsync(url, ct, timeout: TimeSpan.FromSeconds(20));
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawLine in text.AsSpan().EnumerateLines())
            {
                var line = rawLine.Trim();
                var split = line.IndexOfAny(' ', '\t');
                if (split <= 0)
                    continue;
                var hash = line.Slice(0, split);
                var fileName = line.Slice(split + 1).Trim().TrimStart('*');
                if (fileName.StartsWith("./", StringComparison.Ordinal))
                    fileName = fileName.Slice(2);
                if (!fileName.IsEmpty)
                    map[fileName.ToString()] = hash.ToString();
            }
            return map;
        }
        catch (Exception ex)
        {
            Diag.Exception("AppUpdateService.TryGetChecksums", ex);
            return null;
        }
    }

    internal static Task<string?> ExtractPackageAsync(string archivePath, string stagingDir, CancellationToken ct) =>
        ExtractPackageToDirectoryAsync(archivePath, Path.Combine(stagingDir, "payload"), ct);

    internal static async Task<string?> ExtractPackageToDirectoryAsync(string archivePath, string payloadDir, CancellationToken ct)
    {
        Directory.CreateDirectory(payloadDir);
        var payloadRootWithSep = Path.GetFullPath(payloadDir) + Path.DirectorySeparatorChar;

        string? stagedExe = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileCount = 0;
        long totalExtractedBytes = 0;

        // Stream zstd decompression directly into TarReader with a hard read cap (no intermediate app.tar on disk).
        await using var compressed = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var decompressor = new DecompressionStream(compressed);
        await using var bounded = new BoundedReadStream(decompressor, MaxArchiveBytes, leaveOpen: true);
        using var reader = new TarReader(bounded);

        TarEntry? entry;
        while ((entry = await reader.GetNextEntryAsync(copyData: false, ct)) is not null)
        {
            if (entry.EntryType is TarEntryType.Directory or TarEntryType.GlobalExtendedAttributes)
                continue;

            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                throw new InvalidDataException($"Archive contains unsupported entry '{entry.Name}' ({entry.EntryType}).");

            if (!TryNormalizeFlatPackageFileName(entry.Name, out var fileName))
                throw new InvalidDataException($"Archive contains an unsafe or unsupported entry name '{entry.Name}'.");

            if (!seen.Add(fileName))
                throw new InvalidDataException($"Archive contains a duplicate entry '{fileName}'.");

            fileCount++;
            if (fileCount > MaxExtractedFileCount)
                throw new InvalidDataException($"Archive exceeds the {MaxExtractedFileCount}-file limit.");

            var destPath = Path.GetFullPath(Path.Combine(payloadDir, fileName));
            if (!destPath.StartsWith(payloadRootWithSep, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Archive entry '{entry.Name}' escapes the staging directory.");

            var remainingTotal = MaxExtractedTotalBytes - totalExtractedBytes;
            if (remainingTotal <= 0)
                throw new InvalidDataException($"Archive exceeds the {AtomicFile.FormatByteLimit(MaxExtractedTotalBytes)} total limit.");

            var limit = Math.Min(MaxExtractedFileBytes, remainingTotal);
            await using (var output = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                if (entry.DataStream is not null)
                    totalExtractedBytes += await AtomicFile.CopyAsync(entry.DataStream, output, limit, ct);
            }

            if (string.Equals(fileName, ExpectedExeName, StringComparison.OrdinalIgnoreCase))
                stagedExe = destPath;
        }

        return stagedExe is { Length: > 0 } && new FileInfo(stagedExe).Length > 0 ? stagedExe : null;
    }

    internal static bool TryNormalizeFlatPackageFileName(string? entryName, out string fileName)
    {
        fileName = "";
        if (string.IsNullOrWhiteSpace(entryName))
            return false;

        var normalized = entryName.Replace('\\', '/').AsSpan();
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized.Slice(2);

        if (normalized.IsEmpty ||
            normalized.Equals(".", StringComparison.Ordinal) ||
            normalized.Equals("..", StringComparison.Ordinal) ||
            normalized.Contains('/') ||
            normalized.Contains(':') ||
            normalized[^1] is '.' or ' ')
            return false;

        if (normalized.ContainsAny(AppPaths.InvalidFileNameChars))
            return false;

        var dot = normalized.IndexOf('.');
        var stem = dot >= 0 ? normalized.Slice(0, dot) : normalized;
        if (AppPaths.ReservedDeviceNames.Contains(stem.ToString()))
            return false;

        if (normalized.Equals(BackupDirName, StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals(SwapDirName, StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".old", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".new", StringComparison.OrdinalIgnoreCase))
            return false;

        fileName = normalized.ToString();
        return true;
    }

    private static AppUpdateResult Fail(string stagingDir, string? extraDir, string message)
    {
        TryDeleteDirectory(stagingDir);
        if (extraDir is not null)
            TryDeleteDirectory(extraDir);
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
        catch (Exception ex)
        {
            Diag.Exception("AppUpdateService.ReadCurrentVersion", ex);
            return new Version(0, 0, 0, 0);
        }
    }

    private static string ReadCurrentVersionFull()
    {
        try
        {
            var info = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                var plus = info.IndexOf('+');
                var clean = (plus >= 0 ? info[..plus] : info).Trim();
                if (clean.Length > 0 && TryParseSemVer(clean, out _, out _))
                    return clean;
            }
        }
        catch (Exception ex)
        {
            Diag.Exception("AppUpdateService.ReadCurrentVersionFull", ex);
        }

        return CurrentVersionText;
    }

    public static Version? ParseVersion(string? text) =>
        TryParseSemVer(text, out var version, out _) ? version : null;

    internal static bool TryParseSemVer(string? text, out Version version, out string prerelease)
    {
        version = new Version(0, 0, 0, 0);
        prerelease = "";
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var match = VersionPatternRegex().Match(text);
        if (!match.Success)
            return false;

        if (!TryPart(match, 1, out var major) ||
            !TryPart(match, 2, out var minor) ||
            !TryPart(match, 3, out var build) ||
            !TryPart(match, 4, out var revision))
        {
            return false;
        }
        version = new Version(major, minor, build, revision);
        prerelease = match.Groups[5].Success ? match.Groups[5].Value : "";
        return true;

        static bool TryPart(Match m, int group, out int value)
        {
            if (!m.Groups[group].Success)
            {
                value = 0;
                return true;
            }
            return int.TryParse(m.Groups[group].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }
    }

    /// <summary>
    /// True when <paramref name="candidate"/> is newer than <paramref name="current"/>.
    /// Supports SemVer 2.0 pre-release identifiers (e.g. 1.7.0 &gt; 1.7.0-rc.10 &gt; 1.7.0-rc.2 &gt; 1.6.7).
    /// </summary>
    public static bool IsNewer(string? candidate, string? current)
    {
        if (!TryParseSemVer(candidate, out var latest, out var latestPre))
            return false;

        if (!TryParseSemVer(current, out var installed, out var installedPre))
        {
            return !string.Equals(candidate?.Trim().TrimStart('v', 'V'), current?.Trim(),
                StringComparison.OrdinalIgnoreCase);
        }

        var cmp = Normalize(latest).CompareTo(Normalize(installed));
        if (cmp != 0)
            return cmp > 0;

        return ComparePrerelease(latestPre, installedPre) > 0;
    }

    private static int ComparePrerelease(string a, string b)
    {
        var aEmpty = a.Length == 0;
        var bEmpty = b.Length == 0;
        if (aEmpty && bEmpty) return 0;
        if (aEmpty) return 1;  // stable > prerelease
        if (bEmpty) return -1; // prerelease < stable

        var aParts = a.Split('.');
        var bParts = b.Split('.');
        var len = Math.Min(aParts.Length, bParts.Length);
        for (var i = 0; i < len; i++)
        {
            var aPart = aParts[i];
            var bPart = bParts[i];
            if (string.Equals(aPart, bPart, StringComparison.Ordinal))
                continue;

            var aIsNum = int.TryParse(aPart, NumberStyles.None, CultureInfo.InvariantCulture, out var aNum);
            var bIsNum = int.TryParse(bPart, NumberStyles.None, CultureInfo.InvariantCulture, out var bNum);
            if (aIsNum && bIsNum)
                return aNum.CompareTo(bNum);
            if (aIsNum != bIsNum)
                return aIsNum ? -1 : 1; // SemVer: numeric identifiers have lower precedence than non-numeric.
            return string.CompareOrdinal(aPart, bPart);
        }

        return aParts.Length.CompareTo(bParts.Length);
    }

    private static Version Normalize(Version v) =>
        new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    internal const string UpdaterScript = """
param(
    [Parameter(Mandatory = $true)][int]$ParentPid,
    [Parameter(Mandatory = $true)][string]$Target,
    [Parameter(Mandatory = $true)][string]$PayloadDir,
    [Parameter(Mandatory = $true)][string]$StagingDir,
    [switch]$SkipLaunch
)

$ErrorActionPreference = 'Stop'
$LogPath = Join-Path $StagingDir 'update.log'

function Write-UpdateLog([string]$Message) {
    try {
        Add-Content -LiteralPath $LogPath -Value ('{0:o} {1}' -f (Get-Date), $Message)
    } catch { }
}

$TargetDir = Split-Path -Parent $Target
$ExpectedName = [System.IO.Path]::GetFileNameWithoutExtension($Target)
$ExpectedExe = [System.IO.Path]::GetFileName($Target)
$BackupDir = Join-Path $TargetDir 'ShadowsocksGoGui.old'
$LegacyBackup = "$Target.old"
$SwapDir = Join-Path $TargetDir 'ShadowsocksGoGui.new'
$inPlaceSwap = ([System.IO.Path]::GetFullPath($PayloadDir).TrimEnd('\', '/') -ieq [System.IO.Path]::GetFullPath($SwapDir).TrimEnd('\', '/'))
$replaced = $false
$succeeded = $false

try {
    Write-UpdateLog "waiting for parent pid $ParentPid"
    for ($wait = 0; $wait -lt 150; $wait++) {
        $parent = Get-Process -Id $ParentPid -ErrorAction SilentlyContinue
        if ($null -eq $parent) { break }
        if ($parent.ProcessName -ne $ExpectedName) { break }
        Start-Sleep -Milliseconds 400
    }
    Start-Sleep -Milliseconds 600

    $payloadFiles = @(Get-ChildItem -LiteralPath $PayloadDir -File)
    if ($payloadFiles.Count -eq 0) {
        throw 'No files found in staged payload directory.'
    }
    if (-not ($payloadFiles | Where-Object { $_.Name -ieq $ExpectedExe })) {
        throw "Staged payload is missing $ExpectedExe."
    }

    if ($inPlaceSwap) {
        Write-UpdateLog "using $($payloadFiles.Count) pre-staged file(s) in $SwapDir"
    } else {
        Write-UpdateLog "staging $($payloadFiles.Count) file(s) next to target"
        if (Test-Path -LiteralPath $SwapDir) {
            Remove-Item -LiteralPath $SwapDir -Recurse -Force
        }
        [System.IO.Directory]::CreateDirectory($SwapDir) | Out-Null
        foreach ($file in $payloadFiles) {
            Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $SwapDir $file.Name) -Force
        }
    }

    for ($i = 0; $i -lt 30; $i++) {
        $backedUp = [System.Collections.Generic.List[string]]::new()
        $placed = [System.Collections.Generic.List[string]]::new()
        try {
            if (Test-Path -LiteralPath $LegacyBackup) {
                Remove-Item -LiteralPath $LegacyBackup -Force -ErrorAction SilentlyContinue
            }
            if (Test-Path -LiteralPath $BackupDir) {
                Remove-Item -LiteralPath $BackupDir -Recurse -Force
            }
            [System.IO.Directory]::CreateDirectory($BackupDir) | Out-Null

            foreach ($file in $payloadFiles) {
                $dest = Join-Path $TargetDir $file.Name
                if (Test-Path -LiteralPath $dest) {
                    Move-Item -LiteralPath $dest -Destination (Join-Path $BackupDir $file.Name) -Force
                    $backedUp.Add($file.Name)
                }
            }

            foreach ($file in $payloadFiles) {
                $swapFile = Join-Path $SwapDir $file.Name
                $dest = Join-Path $TargetDir $file.Name
                Move-Item -LiteralPath $swapFile -Destination $dest -Force
                $placed.Add($file.Name)
            }

            $replaced = $true
            break
        } catch {
            for ($k = $placed.Count - 1; $k -ge 0; $k--) {
                $name = $placed[$k]
                $dest = Join-Path $TargetDir $name
                $swapFile = Join-Path $SwapDir $name
                try {
                    if (Test-Path -LiteralPath $dest) {
                        Move-Item -LiteralPath $dest -Destination $swapFile -Force
                    }
                } catch { }
            }
            for ($k = $backedUp.Count - 1; $k -ge 0; $k--) {
                $name = $backedUp[$k]
                $backupFile = Join-Path $BackupDir $name
                $dest = Join-Path $TargetDir $name
                try {
                    if (Test-Path -LiteralPath $backupFile) {
                        Move-Item -LiteralPath $backupFile -Destination $dest -Force
                    }
                } catch { }
            }
            Start-Sleep -Milliseconds 500
        }
    }
    if (-not $replaced) { throw 'Could not replace the application files after 30 attempts.' }

    if (-not $SkipLaunch) {
        Write-UpdateLog 'application files replaced; starting new version'
        Start-Process -FilePath $Target -WorkingDirectory $TargetDir
        Write-UpdateLog 'new version started'
    } else {
        Write-UpdateLog 'application files replaced; skipping launch'
    }
    $succeeded = $true
} catch {
    Write-UpdateLog ("ERROR: " + $_.Exception.Message)
    try {
        if (Test-Path -LiteralPath $BackupDir) {
            foreach ($backupFile in @(Get-ChildItem -LiteralPath $BackupDir -File)) {
                $dest = Join-Path $TargetDir $backupFile.Name
                if (-not (Test-Path -LiteralPath $dest) -or $replaced) {
                    Move-Item -LiteralPath $backupFile.FullName -Destination $dest -Force
                }
            }
        }
        if (-not $SkipLaunch -and (Test-Path -LiteralPath $Target)) {
            Start-Process -FilePath $Target -WorkingDirectory $TargetDir
        }
    } catch {
        Write-UpdateLog ("RESTORE ERROR: " + $_.Exception.Message)
    }
} finally {
    Start-Sleep -Milliseconds 1200
    try { if (Test-Path -LiteralPath $SwapDir) { Remove-Item -LiteralPath $SwapDir -Recurse -Force -ErrorAction SilentlyContinue } } catch { }
    try { if (-not $inPlaceSwap -and (Test-Path -LiteralPath $PayloadDir)) { Remove-Item -LiteralPath $PayloadDir -Recurse -Force -ErrorAction SilentlyContinue } } catch { }
    try { Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue } catch { }
    if ($succeeded) {
        try { Remove-Item -LiteralPath $LogPath -Force -ErrorAction SilentlyContinue } catch { }
        try { Remove-Item -LiteralPath $StagingDir -Recurse -Force -ErrorAction SilentlyContinue } catch { }
    }
}
""";
}
