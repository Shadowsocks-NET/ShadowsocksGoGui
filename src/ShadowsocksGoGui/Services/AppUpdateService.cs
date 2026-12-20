using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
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

/// <summary>Update failure whose message is short enough to show directly in the UI.</summary>
public sealed class AppUpdateException : Exception
{
    public AppUpdateException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>
/// Checks the GUI's own GitHub releases and stages a new portable build (exe plus side-by-side native libraries).
/// The running files are replaced by a detached PowerShell helper after the app exits.
/// </summary>
public static class AppUpdateService
{
    private const string Repo = "Shadowsocks-NET/ShadowsocksGoGui";
    private const string ExpectedExeName = "ShadowsocksGoGui.exe";
    private const string BackupDirName = "ShadowsocksGoGui.old";
    private const string SwapDirName = "ShadowsocksGoGui.new";
    private const string ReleasesUrl = "https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases";

    /// <summary>Upper bound for the downloaded archive; uncompressed portable packages are ~110 MB raw and ~30-45 MB compressed.</summary>
    private const long MaxArchiveBytes = 512L * 1024 * 1024;

    /// <summary>Upper bound for any single extracted file.</summary>
    private const long MaxExtractedFileBytes = 256L * 1024 * 1024;

    /// <summary>Upper bound for the total extracted payload size.</summary>
    private const long MaxExtractedTotalBytes = 384L * 1024 * 1024;

    /// <summary>Upper bound for the number of files in a portable package.</summary>
    private const int MaxExtractedFileCount = 64;

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    // Must be declared before CurrentVersion: static field initializers run in textual
    // order, and ReadCurrentVersion -> ParseVersion reads this regex. When it lived at the
    // bottom of the file it was still null while CurrentVersion initialized, the resulting
    // NullReferenceException was swallowed by ReadCurrentVersion, and every build since
    // v1.4.2 reported its version as 0.0.0.
    private static readonly Regex VersionPattern = new(@"(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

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
            try
            {
                File.Delete(legacyFile);
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
            }
        }

        if (Directory.Exists(backupDir))
        {
            try
            {
                Directory.Delete(backupDir, recursive: true);
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
            }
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

    public static async Task<AppUpdateRelease> CheckLatestReleaseAsync(CancellationToken ct = default)
    {
        const string apiUrl = $"https://api.github.com/repos/{Repo}/releases/latest";
        Exception apiError;
        try
        {
            var json = await GetStringWithFallbackAsync(apiUrl, TimeSpan.FromSeconds(20), ct);
            return ParseReleaseJson(json);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Diag.Exception("AppUpdateService.CheckLatestRelease", ex);
            apiError = ex;
        }

        // api.github.com is blocked or rate-limited on some networks while github.com
        // (where the release assets live) still works. The releases/latest redirect exposes
        // the tag, and asset names follow a fixed pattern, so build the release from it.
        try
        {
            return await CheckLatestReleaseFromWebAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception webError)
        {
            Diag.Exception("AppUpdateService.CheckLatestReleaseWeb", webError);
            throw new AppUpdateException(
                $"API: {RootMessage(apiError)} | github.com: {RootMessage(webError)}",
                new AggregateException(apiError, webError));
        }
    }

    private static string RootMessage(Exception ex)
    {
        var root = ex.GetBaseException();
        var message = root.Message;
        return string.IsNullOrWhiteSpace(message) ? root.GetType().Name : message;
    }

    private static AppUpdateRelease ParseReleaseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var release = new AppUpdateRelease
        {
            TagName = root.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "",
            HtmlUrl = root.TryGetProperty("html_url", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() ?? "" : "",
            PublishedAt = root.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "",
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
        var zipSuffix = $"-windows-{arch}-portable.zip";
        var match = assets.FirstOrDefault(a => a.Name.EndsWith(zipSuffix, StringComparison.OrdinalIgnoreCase));
        // Windows ARM64 can emulate x64 binaries, but x64 cannot run ARM64 binaries.
        if (string.IsNullOrEmpty(match.Name) && arch == "arm64")
        {
            match = assets.FirstOrDefault(a =>
                a.Name.EndsWith("-windows-x64-portable.zip", StringComparison.OrdinalIgnoreCase));
        }
        // Fallback to portable .tar.zst if a release only ships tar.zst.
        if (string.IsNullOrEmpty(match.Name))
        {
            var tarSuffix = $"-windows-{arch}-portable.tar.zst";
            match = assets.FirstOrDefault(a => a.Name.EndsWith(tarSuffix, StringComparison.OrdinalIgnoreCase));
        }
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
        var latest = ParseVersion(release.TagName);
        release.HasUpdate = latest is not null && Normalize(latest) > Normalize(CurrentVersion);
    }

    private static async Task<AppUpdateRelease> CheckLatestReleaseFromWebAsync(CancellationToken ct)
    {
        var url = $"https://github.com/{Repo}/releases/latest";
        var resolvedUri = await ResolveReleaseRedirectWithFallbackAsync(url, TimeSpan.FromSeconds(20), ct);
        var tag = ParseTagFromReleasePageUrl(resolvedUri.ToString());
        if (tag is null)
            throw new HttpRequestException("Could not read the latest release tag from GitHub.");

        var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var assetName = $"ShadowsocksGoGui-{tag}-windows-{arch}-portable.zip";
        var release = new AppUpdateRelease
        {
            TagName = tag,
            HtmlUrl = $"https://github.com/{Repo}/releases/tag/{Uri.EscapeDataString(tag)}",
            AssetName = assetName,
            // Asset names are deterministic (release workflow); null digest makes the
            // installer verify against the release's SHA256SUMS.txt instead.
            AssetUrl = $"https://github.com/{Repo}/releases/download/{Uri.EscapeDataString(tag)}/{assetName}",
        };
        SetHasUpdate(release);
        return release;
    }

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

    /// <summary>Downloads, verifies and extracts the portable exe into a staging folder.</summary>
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
        var isZip = IsZipAsset(release.AssetName, release.AssetUrl);
        var archivePath = Path.Combine(stagingDir, isZip ? "app.zip" : "app.tar.zst");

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
            using (var tracked = await SendWithFallbackAsync(release.AssetUrl, HttpCompletionOption.ResponseHeadersRead,
                       TimeSpan.FromMinutes(10), ct))
            {
                var response = tracked.Response;
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is > MaxArchiveBytes)
                    return Fail(stagingDir, inPlacePayloadDir, $"Archive exceeds the {MaxArchiveBytes / (1024 * 1024)} MB limit.");
                var total = response.Content.Headers.ContentLength ?? release.AssetSize;
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var target = File.Create(archivePath);
                await AtomicFile.CopyAsync(source, target, MaxArchiveBytes, total, progress, ct);
            }

            if (release.AssetSize > 0)
            {
                var downloaded = new FileInfo(archivePath).Length;
                if (downloaded != release.AssetSize)
                    return Fail(stagingDir, inPlacePayloadDir, $"Downloaded size mismatch ({downloaded} != {release.AssetSize}).");
            }

            if (!await VerifyArchiveAsync(release, archivePath, ct))
                return Fail(stagingDir, inPlacePayloadDir, "SHA-256 verification failed.");

            var payloadDir = inPlacePayloadDir ?? Path.Combine(stagingDir, "payload");
            if (Directory.Exists(payloadDir))
                Directory.Delete(payloadDir, recursive: true);

            var staged = await ExtractPackageToDirectoryAsync(archivePath, payloadDir, ct);
            if (staged is null)
                return Fail(stagingDir, inPlacePayloadDir, "The archive did not contain ShadowsocksGoGui.exe.");

            try
            {
                File.Delete(archivePath);
            }
            catch
            {
            }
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
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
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

    private static HttpClient CreateHttpClient(TimeSpan timeout, Uri? proxy)
    {
        // Explicit proxy before the first request; see CoreWebProxy for why the ambient
        // system proxy cannot be relied on. A null proxy forces a direct connection.
        // Redirects are followed manually so an https -> http downgrade can never happen.
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            UseProxy = proxy is not null,
            Proxy = proxy is not null ? new WebProxy(proxy) : null,
        };
        var http = new HttpClient(handler) { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ShadowsocksGoGui/" + CurrentVersionText);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    private static bool IsRedirect(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static Uri ResolveHttpsRedirect(Uri current, HttpResponseMessage response)
    {
        var location = response.Headers.Location
            ?? throw new HttpRequestException("Redirect response has no Location header.");
        Uri? next;
        if (location.IsAbsoluteUri)
        {
            next = location;
        }
        else if (!Uri.TryCreate(current, location, out next))
        {
            throw new HttpRequestException("Redirect response has an invalid Location header.");
        }
        if (!string.Equals(next.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Refusing to follow a redirect from https to a non-HTTPS URL.");
        return next;
    }

    private static async Task<HttpResponseMessage> SendFollowingHttpsRedirectsAsync(
        HttpClient http, Uri destination, HttpCompletionOption completion, CancellationToken ct)
    {
        const int maxRedirects = 5;
        var current = destination;
        for (var hop = 0; hop <= maxRedirects; hop++)
        {
            var response = await http.GetAsync(current, completion, ct);
            if (!IsRedirect(response.StatusCode))
                return response;
            try
            {
                current = ResolveHttpsRedirect(current, response);
            }
            finally
            {
                response.Dispose();
            }
        }
        throw new HttpRequestException("Too many redirects.");
    }

    /// <summary>Follows HTTPS redirects on github.com without downloading HTML page bodies.</summary>
    private static async Task<Uri> ResolveReleaseRedirectWithFallbackAsync(
        string url, TimeSpan timeout, CancellationToken ct)
    {
        if (!SafeHttp.TryParseHttps(url, out var destination, out var parseError))
            throw new AppUpdateException(parseError);

        var failures = new List<string>();
        Exception? lastError = null;
        foreach (var route in CoreWebProxy.GetRoutes(destination))
        {
            using var http = CreateHttpClient(timeout, route.ProxyUri);
            try
            {
                var current = destination;
                for (var hop = 0; hop <= 5; hop++)
                {
                    using var response = await http.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, ct);
                    if (IsRedirect(response.StatusCode))
                    {
                        current = ResolveHttpsRedirect(current, response);
                        if (ParseTagFromReleasePageUrl(current.ToString()) is not null)
                            return current;
                        continue;
                    }
                    response.EnsureSuccessStatusCode();
                    return response.RequestMessage?.RequestUri ?? current;
                }
                throw new HttpRequestException("Too many redirects.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Diag.Exception($"AppUpdateService.Redirect via {route.Name}", ex);
                lastError = ex;
                var reason = ex is TaskCanceledException ? "timed out" : RootMessage(ex);
                failures.Add($"{route.Name}: {reason}");
            }
        }

        throw new AppUpdateException(string.Join("; ", failures), lastError);
    }

    /// <summary>
    /// Response plus the HttpClient that produced it, so a streamed body keeps its
    /// connection pool alive until the caller disposes the pair.
    /// </summary>
    private sealed class TrackedResponse : IDisposable
    {
        private readonly HttpClient _client;
        public HttpResponseMessage Response { get; }

        public TrackedResponse(HttpClient client, HttpResponseMessage response)
        {
            _client = client;
            Response = response;
        }

        public void Dispose()
        {
            Response.Dispose();
            _client.Dispose();
        }
    }

    /// <summary>
    /// Sends a GET trying every route in order: the core's local HTTP listener, the
    /// Windows system proxy, then a direct connection. Only transport failures fall
    /// through to the next route; any HTTP response (even an error status) is returned.
    /// </summary>
    private static async Task<TrackedResponse> SendWithFallbackAsync(
        string url, HttpCompletionOption completion, TimeSpan timeout, CancellationToken ct)
    {
        if (!SafeHttp.TryParseHttps(url, out var destination, out var parseError))
            throw new AppUpdateException(parseError);

        var failures = new List<string>();
        Exception? lastError = null;
        foreach (var route in CoreWebProxy.GetRoutes(destination))
        {
            var http = CreateHttpClient(timeout, route.ProxyUri);
            try
            {
                var response = await SendFollowingHttpsRedirectsAsync(http, destination, completion, ct);
                return new TrackedResponse(http, response);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                http.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                // A timeout surfaces as TaskCanceledException while the caller's token is live.
                Diag.Exception($"AppUpdateService.GET via {route.Name}", ex);
                http.Dispose();
                lastError = ex;
                var reason = ex is TaskCanceledException ? "timed out" : RootMessage(ex);
                failures.Add($"{route.Name}: {reason}");
            }
        }

        throw new AppUpdateException(string.Join("; ", failures), lastError);
    }

    private static async Task<string> GetStringWithFallbackAsync(string url, TimeSpan timeout, CancellationToken ct)
    {
        using var tracked = await SendWithFallbackAsync(url, HttpCompletionOption.ResponseContentRead, timeout, ct);
        tracked.Response.EnsureSuccessStatusCode();
        return await tracked.Response.Content.ReadAsStringAsync(ct);
    }

    /// <summary>
    /// Verifies the downloaded archive. Prefers the per-asset digest GitHub exposes; for releases
    /// that predate that field it falls back to the SHA256SUMS.txt published by the release workflow.
    /// </summary>
    private static async Task<bool> VerifyArchiveAsync(AppUpdateRelease release, string archivePath,
        CancellationToken ct)
    {
        var actual = await AtomicFile.ComputeSha256Async(archivePath, ct);

        if (release.AssetDigest is { Length: > 0 } digest)
        {
            if (AtomicFile.MatchesSha256(actual, digest))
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
                    AtomicFile.MatchesSha256(actual, expected))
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
            var text = await GetStringWithFallbackAsync(url, TimeSpan.FromSeconds(20), ct);
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in text.Split('\n'))
            {
                var parts = line.Trim().Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2)
                    continue;
                var fileName = parts[1].Trim().TrimStart('*');
                if (fileName.StartsWith("./", StringComparison.Ordinal))
                    fileName = fileName[2..];
                map[fileName] = parts[0];
            }
            return map;
        }
        catch (Exception ex)
        {
            Diag.Exception("AppUpdateService.TryGetChecksums", ex);
            return null;
        }
    }

    private static bool IsZipAsset(string? assetName, string? assetUrl) =>
        (assetName?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (assetUrl?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ?? false);

    internal static Task<string?> ExtractPackageAsync(string archivePath, string stagingDir, CancellationToken ct) =>
        ExtractPackageToDirectoryAsync(archivePath, Path.Combine(stagingDir, "payload"), ct);

    internal static async Task<string?> ExtractPackageToDirectoryAsync(string archivePath, string payloadDir, CancellationToken ct)
    {
        Directory.CreateDirectory(payloadDir);
        var payloadRootWithSep = Path.GetFullPath(payloadDir) + Path.DirectorySeparatorChar;

        if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return await ExtractZipPackageAsync(archivePath, payloadDir, payloadRootWithSep, ct);

        return await ExtractTarZstPackageAsync(archivePath, payloadDir, payloadRootWithSep, ct);
    }

    private static async Task<string?> ExtractZipPackageAsync(
        string archivePath, string payloadDir, string payloadRootWithSep, CancellationToken ct)
    {
        string? stagedExe = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileCount = 0;
        long totalExtractedBytes = 0;

        await using var fileStream = File.OpenRead(archivePath);
        using var archive = new ZipArchive(fileStream, ZipArchiveMode.Read, leaveOpen: false);

        foreach (var entry in archive.Entries)
        {
            // Skip directory entries (trailing slash, empty name).
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                continue;

            // Reject Unix symlinks stored in ZIP external attributes (S_IFLNK = 0xA000).
            var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
                throw new InvalidDataException($"Archive contains unsupported symbolic link '{entry.FullName}'.");

            if (!TryNormalizeFlatPackageFileName(entry.FullName, out var fileName))
                throw new InvalidDataException($"Archive contains an unsafe or unsupported entry name '{entry.FullName}'.");

            if (!seen.Add(fileName))
                throw new InvalidDataException($"Archive contains a duplicate entry '{fileName}'.");

            fileCount++;
            if (fileCount > MaxExtractedFileCount)
                throw new InvalidDataException($"Archive exceeds the {MaxExtractedFileCount}-file limit.");

            var destPath = Path.GetFullPath(Path.Combine(payloadDir, fileName));
            if (!destPath.StartsWith(payloadRootWithSep, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Archive entry '{entry.FullName}' escapes the staging directory.");

            var remainingTotal = MaxExtractedTotalBytes - totalExtractedBytes;
            if (remainingTotal <= 0)
                throw new InvalidDataException($"Archive exceeds the {AtomicFile.FormatByteLimit(MaxExtractedTotalBytes)} total limit.");

            var limit = Math.Min(MaxExtractedFileBytes, remainingTotal);
            await using var entryStream = entry.Open();
            await using (var output = File.Create(destPath))
            {
                totalExtractedBytes += await AtomicFile.CopyAsync(entryStream, output, limit, ct);
            }

            if (string.Equals(fileName, ExpectedExeName, StringComparison.OrdinalIgnoreCase))
                stagedExe = destPath;
        }

        return stagedExe is { Length: > 0 } && new FileInfo(stagedExe).Length > 0 ? stagedExe : null;
    }

    private static async Task<string?> ExtractTarZstPackageAsync(
        string archivePath, string payloadDir, string payloadRootWithSep, CancellationToken ct)
    {
        string? stagedExe = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileCount = 0;
        long totalExtractedBytes = 0;

        // Stream zstd decompression directly into TarReader with a hard read cap (no intermediate app.tar on disk).
        await using var compressed = File.OpenRead(archivePath);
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
            await using (var output = File.Create(destPath))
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

        var normalized = entryName.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];

        if (normalized.Length == 0 ||
            normalized is "." or ".." ||
            normalized.Contains('/') ||
            normalized.Contains(':') ||
            normalized.EndsWith('.') ||
            normalized.EndsWith(' '))
            return false;

        if (normalized.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;

        foreach (var ch in normalized)
        {
            if (ch < 0x20)
                return false;
        }

        var dot = normalized.IndexOf('.');
        var stem = dot >= 0 ? normalized[..dot] : normalized;
        if (ReservedDeviceNames.Contains(stem))
            return false;

        if (string.Equals(normalized, BackupDirName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, SwapDirName, StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".old", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".new", StringComparison.OrdinalIgnoreCase))
            return false;

        fileName = normalized;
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
            // Never fail startup, but leave a trace: a silent 0.0.0 hid a real bug before.
            Diag.Exception("AppUpdateService.ReadCurrentVersion", ex);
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

        if (!TryPart(match, 1, out var major) ||
            !TryPart(match, 2, out var minor) ||
            !TryPart(match, 3, out var build) ||
            !TryPart(match, 4, out var revision))
        {
            return null;
        }
        return new Version(major, minor, build, revision);

        static bool TryPart(Match m, int group, out int value)
        {
            if (!m.Groups[group].Success)
            {
                value = 0;
                return true;
            }
            return int.TryParse(m.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }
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
