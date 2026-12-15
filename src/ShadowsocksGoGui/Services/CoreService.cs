using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShadowsocksGoGui.Models;
using ZstdSharp;

namespace ShadowsocksGoGui.Services;

public sealed class CoreRelease
{
    public string TagName { get; set; } = "";
    public string HtmlUrl { get; set; } = "";
    public string PublishedAt { get; set; } = "";
    public List<CoreAsset> Assets { get; set; } = new();
    public string? AssetName { get; set; }
    public string? AssetUrl { get; set; }
    public string? AssetDigest { get; set; }
    public long AssetSize { get; set; }
    public bool HasUpdate { get; set; }
}

public sealed class CoreAsset
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string? Digest { get; set; }
    public long Size { get; set; }
}

public sealed class CoreRunResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>Locates, runs and updates the shadowsocks-go core binary.</summary>
public sealed class CoreService
{
    private sealed class CoreRunState
    {
        public string ExePath { get; init; } = "";
        public volatile bool KeepSystemProxyOnExit;
        public bool StartupDone;
        public bool ExitedFired;
    }

    private readonly object _gate = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly Action<SystemProxyService.ProxyEndpoint?> _applySystemProxy;
    private Process? _process;
    private CoreRunState? _runState;
    private readonly List<string> _log = new();
    private const int MaxLogLines = 2000;
    private CoreLogWriter? _fileLog;
    private bool _logToFile = true;
    private int _logRetentionDays = 30;

    /// <summary>Upper bound for a downloaded core archive; the real one is ~10 MB.</summary>
    private const long MaxArchiveBytes = 512L * 1024 * 1024;

    /// <summary>Upper bound for the extracted executable; the real one is ~30 MB.</summary>
    private const long MaxCoreBytes = 256L * 1024 * 1024;

    public CoreService() : this(DefaultApplySystemProxy)
    {
    }

    internal CoreService(Action<SystemProxyService.ProxyEndpoint?> applySystemProxy)
    {
        _applySystemProxy = applySystemProxy;
    }

    private static void DefaultApplySystemProxy(SystemProxyService.ProxyEndpoint? endpoint)
    {
        if (endpoint is null)
            SystemProxyService.Disable();
        else
            SystemProxyService.Enable(endpoint);
    }

    public event EventHandler<string>? LogLine;
    public event EventHandler? StateChanged;

    /// <summary>
    /// Turns the daily core log files on or off. Disabling closes the current files; the
    /// next start opens them again with the new retention window.
    /// </summary>
    public void ConfigureFileLogging(bool enabled, int retentionDays)
    {
        CoreLogWriter? closing = null;
        lock (_gate)
        {
            _logToFile = enabled;
            _logRetentionDays = Math.Max(0, retentionDays);
            if (!enabled)
            {
                closing = _fileLog;
                _fileLog = null;
            }
            else if (_fileLog is not null && _fileLog.RetentionDays != _logRetentionDays)
            {
                closing = _fileLog;
                _fileLog = null;
            }
        }

        closing?.Dispose();
    }

    /// <summary>Writes everything queued to the core log files; called on stop and exit.</summary>
    public void FlushFileLog()
    {
        CoreLogWriter? writer;
        lock (_gate)
            writer = _fileLog;
        writer?.Flush();
    }

    public string? CurrentCoreLogDirectory => _logToFile ? AppPaths.CoreLogsDir : null;

    private CoreLogWriter? EnsureFileLog()
    {
        lock (_gate)
        {
            if (!_logToFile)
                return null;
            if (_fileLog is not null)
                return _fileLog;
            try
            {
                _fileLog = new CoreLogWriter(AppPaths.CoreLogsDir, _logRetentionDays);
                return _fileLog;
            }
            catch (Exception ex)
            {
                _logToFile = false;
                Diag.Exception("CoreService.EnsureFileLog", ex);
                return null;
            }
        }
    }

    public IReadOnlyList<string> LogSnapshot()
    {
        lock (_gate) return _log.ToArray();
    }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
                return _process is { HasExited: false };
        }
    }

    public int? ProcessId
    {
        get
        {
            lock (_gate)
                return _process is { HasExited: false } ? _process.Id : null;
        }
    }

    public static string LocateExecutable(AppSettings settings)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(settings.CorePath))
            candidates.Add(settings.CorePath.Trim());
        candidates.Add(AppPaths.BundledCorePath);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, AppPaths.CoreExecutableName));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "core", AppPaths.CoreExecutableName));

        foreach (var candidate in candidates)
        {
            try
            {
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
            catch
            {
            }
        }

        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), AppPaths.CoreExecutableName);
                if (File.Exists(p))
                    return p;
            }
            catch
            {
            }
        }
        return "";
    }

    /// <summary>
    /// Returns the directory that contains the configured core executable.
    /// Relative paths in a core configuration are resolved against this directory.
    /// </summary>
    public static string GetCoreDirectory(AppSettings settings) =>
        GetCoreDirectory(LocateExecutable(settings));

    public static string GetCoreDirectory(string exePath) =>
        ResolveExecutableDirectory(exePath) ?? AppContext.BaseDirectory;

    private static string? ResolveExecutableDirectory(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return null;
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(exePath));
            return !string.IsNullOrEmpty(directory) && Directory.Exists(directory) ? directory : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Creates the start info for the core and pins its working directory to the
    /// core executable's folder. When the GUI is launched from the Windows startup
    /// entry, the current directory is typically System32, so core-relative paths
    /// such as maxmind-geoip/Country.mmdb would otherwise fail to resolve.
    /// </summary>
    private static ProcessStartInfo CreateCoreStartInfo(string exePath)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        if (ResolveExecutableDirectory(exePath) is { } directory)
            psi.WorkingDirectory = directory;

        return psi;
    }

    public static async Task<string> GetVersionAsync(string exePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return "";
        try
        {
            var psi = CreateCoreStartInfo(exePath);
            psi.ArgumentList.Add("-version");

            using var p = Process.Start(psi);
            if (p is null)
                return "";
            var outputTask = p.StandardOutput.ReadToEndAsync(ct);
            var errTask = p.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            try
            {
                await p.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                return "";
            }
            var output = await outputTask;
            var err = await errTask;
            var text = string.IsNullOrWhiteSpace(output) ? err : output;
            return text.Trim().Split('\n')[0].Trim();
        }
        catch
        {
            return "";
        }
    }

    public async Task<(bool Ok, string Output)> TestConfigAsync(string exePath, string configPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return (false, "shadowsocks-go executable not found.");
        try
        {
            var psi = CreateCoreStartInfo(exePath);
            psi.ArgumentList.Add("-confPath");
            psi.ArgumentList.Add(configPath);
            psi.ArgumentList.Add("-testConf");
            psi.ArgumentList.Add("-zapConf");
            psi.ArgumentList.Add("console-nocolor");

            using var p = Process.Start(psi);
            if (p is null)
                return (false, "Failed to start process.");

            var outputTask = p.StandardOutput.ReadToEndAsync(ct);
            var errorTask = p.StandardError.ReadToEndAsync(ct);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                await p.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                return (false, "Configuration test timed out.");
            }

            var output = await outputTask;
            var error = await errorTask;
            var text = (output + "\n" + error).Trim();
            return (p.ExitCode == 0, text.Length == 0 ? $"exit code {p.ExitCode}" : text);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public Task<CoreRunResult> StartAsync(string exePath, string configPath, string logLevel, SystemProxyService.ProxyEndpoint? proxyEndpoint = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return Task.FromResult(new CoreRunResult { Success = false, Message = "shadowsocks-go executable not found. Set its path in Settings." });

        var psi = CreateCoreStartInfo(exePath);
        psi.ArgumentList.Add("-confPath");
        psi.ArgumentList.Add(configPath);
        psi.ArgumentList.Add("-zapConf");
        psi.ArgumentList.Add("console-nocolor");
        psi.ArgumentList.Add("-logLevel");
        psi.ArgumentList.Add(string.IsNullOrWhiteSpace(logLevel) ? "warn" : logLevel);

        return StartProcessAsync(psi, proxyEndpoint, TimeSpan.FromMilliseconds(900), ct);
    }

    internal async Task<CoreRunResult> StartProcessAsync(
        ProcessStartInfo psi,
        SystemProxyService.ProxyEndpoint? proxyEndpoint = null,
        TimeSpan? startupProbeDelay = null,
        CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct);
        Process? process = null;
        CoreRunState? runState = null;
        try
        {
            if (IsRunning)
                return new CoreRunResult { Success = false, Message = "Already running." };

            var fullExePath = ResolvePathSafe(psi.FileName);
            runState = new CoreRunState { ExePath = fullExePath };
            process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var capturedProcess = process;
            var capturedState = runState;
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) AppendLog(e.Data, CoreLogStream.StdOut); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) AppendLog(e.Data, CoreLogStream.StdErr); };
            process.Exited += (_, _) => HandleProcessExited(capturedProcess, capturedState);

            if (!process.Start())
            {
                process.Dispose();
                return new CoreRunResult { Success = false, Message = "Failed to start shadowsocks-go." };
            }

            lock (_gate)
            {
                _process = process;
                _runState = runState;
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            AppendLog($"[gui] started {psi.FileName} (pid {process.Id})", fromCore: false);
            StateChanged?.Invoke(this, EventArgs.Empty);

            await Task.Delay(startupProbeDelay ?? TimeSpan.FromMilliseconds(900), ct);
            if (TryGetExitedCode(process, out var earlyExitCode))
            {
                FinishFailedStartup(process, runState);
                return new CoreRunResult
                {
                    Success = false,
                    Message = $"shadowsocks-go exited immediately (code {earlyExitCode}). Check the log for details.",
                };
            }

            _applySystemProxy(proxyEndpoint);
            if (TryGetExitedCode(process, out var postProxyExitCode))
            {
                FinishFailedStartup(process, runState);
                return new CoreRunResult
                {
                    Success = false,
                    Message = $"shadowsocks-go exited immediately (code {postProxyExitCode}). Check the log for details.",
                };
            }

            bool exitedAlready;
            lock (_gate)
            {
                runState.StartupDone = true;
                exitedAlready = runState.ExitedFired;
            }
            if (exitedAlready)
            {
                try { process.Dispose(); } catch { }
            }

            return new CoreRunResult { Success = true, Message = "Running." };
        }
        catch (Exception ex)
        {
            if (process is not null)
            {
                try { process.Kill(true); } catch { }
                if (runState is not null)
                    FinishFailedStartup(process, runState);
                else
                    try { process.Dispose(); } catch { }
            }
            return new CoreRunResult { Success = false, Message = ex.Message };
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private void FinishFailedStartup(Process process, CoreRunState runState)
    {
        bool wasCurrent;
        bool exitedFired;
        lock (_gate)
        {
            wasCurrent = ReferenceEquals(_process, process);
            if (wasCurrent)
            {
                _process = null;
                _runState = null;
            }
            runState.StartupDone = true;
            exitedFired = runState.ExitedFired;
        }
        if (wasCurrent && !runState.KeepSystemProxyOnExit)
            _applySystemProxy(null);
        if (wasCurrent)
            StateChanged?.Invoke(this, EventArgs.Empty);
        if (exitedFired || wasCurrent)
        {
            try { process.Dispose(); } catch { }
        }
    }

    private void HandleProcessExited(Process process, CoreRunState runState)
    {
        var hasCode = TryGetExitedCode(process, out var exitCode);
        AppendLog(hasCode ? $"[core] process exited (code {exitCode})" : "[core] process exited", fromCore: false);

        bool isCurrent;
        bool shouldDispose;
        lock (_gate)
        {
            runState.ExitedFired = true;
            isCurrent = ReferenceEquals(_process, process);
            if (isCurrent)
            {
                _process = null;
                _runState = null;
            }
            shouldDispose = runState.StartupDone;
        }

        if (isCurrent)
        {
            if (!runState.KeepSystemProxyOnExit)
                _applySystemProxy(null);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        if (shouldDispose)
        {
            try { process.Dispose(); } catch { }
        }
    }

    private static bool TryGetExitedCode(Process process, out int exitCode)
    {
        exitCode = -1;
        try
        {
            if (!process.HasExited)
                return false;
            exitCode = process.ExitCode;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ResolvePathSafe(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    /// <summary>
    /// Synchronous last-resort kill used from the process-exit handler, where awaiting a task
    /// would block the thread that the continuation needs.
    /// </summary>
    public void KillIfRunning()
    {
        Process? p;
        lock (_gate) p = _process;
        if (p is null)
            return;

        try
        {
            if (p.HasExited)
                return;
            p.Kill(true);
            AppendLog("[gui] core killed during shutdown", fromCore: false);
        }
        catch
        {
            // The process may have exited between the check and the kill.
        }
    }

    public async Task StopAsync(bool keepSystemProxy = false)
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            Process? p;
            CoreRunState? state;
            lock (_gate)
            {
                p = _process;
                state = _runState;
                if (state is not null)
                    state.KeepSystemProxyOnExit = keepSystemProxy;
                _process = null;
                _runState = null;
            }

            if (p is null)
            {
                if (!keepSystemProxy)
                    _applySystemProxy(null);
                return;
            }

            try
            {
                if (!p.HasExited)
                {
                    AppendLog("[gui] stopping core", fromCore: false);
                    p.Kill(true);
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    try { await p.WaitForExitAsync(cts.Token); } catch { }
                }
            }
            catch (Exception ex)
            {
                AppendLog("[gui] stop failed: " + ex.Message, fromCore: false);
            }
            finally
            {
                try { p.Dispose(); } catch { }
                if (!keepSystemProxy)
                    _applySystemProxy(null);
                // The process is gone, so nothing else will be written: flush before returning.
                FlushFileLog();
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public void ClearLog()
    {
        lock (_gate) _log.Clear();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AppendLog(string line, CoreLogStream stream = CoreLogStream.StdOut, bool fromCore = true)
    {
        // Core info-level lines include targetAddress/username for every connection.
        // Redact at ingest so the log box, clipboard and screenshots stay safe.
        var stamped = $"{DateTime.Now:HH:mm:ss} {PrivacyText.RedactLogLine(line)}";
        lock (_gate)
        {
            _log.Add(stamped);
            if (_log.Count > MaxLogLines)
                _log.RemoveRange(0, _log.Count - MaxLogLines);
        }
        LogLine?.Invoke(this, stamped);

        // The files on disk keep the core's own text: redacting targetAddress and username
        // would leave nothing to debug with. They live in a 0700 folder with 0600 files, and
        // the README states that they contain connection targets.
        var fileLog = EnsureFileLog();
        fileLog?.Enqueue(stream, fromCore ? line : $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}");
    }

    // -----------------------------------------------------------------------
    // Updates
    // -----------------------------------------------------------------------

    public static string PlatformAssetSuffix()
    {
        var arch = RuntimeInformation.ProcessArchitecture;
        if (OperatingSystem.IsWindows())
            return arch == Architecture.Arm64 ? "windows-arm64.tar.zst" : "windows-x86-64-v2.tar.zst";
        if (OperatingSystem.IsMacOS())
            return arch == Architecture.Arm64 ? "macos-arm64.tar.zst" : "macos-x86-64-v3.tar.zst";
        if (OperatingSystem.IsLinux())
        {
            if (arch == Architecture.Arm64) return "linux-arm64.tar.zst";
            return IsMusl() ? "linux-x86-64-v2.tar.zst" : "linux-glibc-x86-64-v2.tar.zst";
        }
        return "";
    }

    private static bool IsMusl()
    {
        try
        {
            foreach (var dir in new[] { "/lib", "/usr/lib", "/usr/local/lib" })
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir))
                    if (Path.GetFileName(f).StartsWith("ld-musl-", StringComparison.Ordinal))
                        return true;
            }
        }
        catch { }
        return false;
    }

    public static async Task<CoreRelease?> CheckLatestReleaseAsync(string currentVersion, CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ShadowsocksGoGui/1.0");
            var json = await http.GetStringAsync(
                "https://api.github.com/repos/database64128/shadowsocks-go/releases/latest", ct);
            return ParseLatestRelease(json, currentVersion);
        }
        catch
        {
            return null;
        }
    }

    internal static CoreRelease ParseLatestRelease(string json, string currentVersion)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var release = new CoreRelease
        {
            TagName = root.TryGetProperty("tag_name", out var tag) ? tag.GetString() ?? "" : "",
            HtmlUrl = root.TryGetProperty("html_url", out var html) ? html.GetString() ?? "" : "",
            PublishedAt = root.TryGetProperty("published_at", out var pub) ? pub.GetString() ?? "" : "",
        };

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                release.Assets.Add(new CoreAsset
                {
                    Name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                    Url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "",
                    Digest = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String
                        ? d.GetString()
                        : null,
                    Size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var size) ? size : 0,
                });
            }
        }

        var suffix = PlatformAssetSuffix();
        var match = release.Assets.FirstOrDefault(a =>
            a.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

        if (match is not null)
        {
            release.AssetName = match.Name;
            release.AssetUrl = match.Url;
            release.AssetDigest = match.Digest;
            release.AssetSize = match.Size;
        }
        else
        {
            Diag.Log($"CoreService: no asset ends with '{suffix}' ({release.Assets.Count} assets)");
        }

        // String containment is not a version comparison: "1.1.10" contains "1.1.1",
        // which used to hide every update after the first one.
        release.HasUpdate = AppUpdateService.IsNewer(release.TagName, currentVersion);
        return release;
    }

    internal static async Task<(bool Ok, string Error)> VerifyArchiveAsync(
        CoreRelease release, string archivePath, CancellationToken ct = default)
    {
        if (release.AssetSize > 0)
        {
            var downloaded = new FileInfo(archivePath).Length;
            if (downloaded != release.AssetSize)
                return (false, $"Downloaded size mismatch ({downloaded} != {release.AssetSize}).");
        }

        if (string.IsNullOrWhiteSpace(release.AssetDigest))
        {
            Diag.Log("CoreService: no SHA-256 digest available for this asset, refusing to install");
            return (false, "Release asset SHA-256 digest is missing; refusing to install unverified core.");
        }

        var actual = await AtomicFile.ComputeSha256Async(archivePath, ct);
        if (!AtomicFile.MatchesSha256(actual, release.AssetDigest))
        {
            Diag.Log("CoreService: SHA-256 digest mismatch");
            return (false, "SHA-256 verification failed for downloaded core archive.");
        }

        return (true, "");
    }

    private bool IsRunningSameExecutable(string path)
    {
        var fullTarget = ResolvePathSafe(path);
        lock (_gate)
        {
            if (_process is not { HasExited: false } || _runState is null)
                return false;
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            return string.Equals(_runState.ExePath, fullTarget, comparison);
        }
    }

    public async Task<(bool Ok, string Message)> DownloadCoreAsync(
        CoreRelease release,
        IProgress<(long Received, long Total)>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(release.AssetUrl))
            return (false, "No release asset matches this platform.");

        var tempDir = Path.Combine(Path.GetTempPath(), "ssgo-gui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var archivePath = Path.Combine(tempDir, "core.tar.zst");
        var tarPath = Path.Combine(tempDir, "core.tar");

        try
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("ShadowsocksGoGui/1.0");
                using var response = await http.GetAsync(release.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is > MaxArchiveBytes)
                    return (false, $"Core archive exceeds the {MaxArchiveBytes / (1024 * 1024)} MB limit.");
                var total = response.Content.Headers.ContentLength ?? release.AssetSize;
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var target = File.Create(archivePath);
                await AtomicFile.CopyAsync(source, target, MaxArchiveBytes, total, progress, ct);
            }

            var (verified, verifyError) = await VerifyArchiveAsync(release, archivePath, ct);
            if (!verified)
                return (false, verifyError);

            await using (var compressed = File.OpenRead(archivePath))
            await using (var decompressor = new DecompressionStream(compressed))
            await using (var tarStream = File.Create(tarPath))
            {
                // Guards against a decompression bomb: a few KB of zstd can expand to gigabytes.
                await AtomicFile.CopyAsync(decompressor, tarStream, MaxArchiveBytes, ct);
            }

            string? coreEntry = null;
            await using (var tar = File.OpenRead(tarPath))
            using (var reader = new TarReader(tar))
            {
                TarEntry? entry;
                while ((entry = await reader.GetNextEntryAsync(copyData: false, ct)) is not null)
                {
                    if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                        continue;
                    var fileName = Path.GetFileName(entry.Name);
                    var expected = OperatingSystem.IsWindows() ? "shadowsocks-go.exe" : "shadowsocks-go";
                    if (!string.Equals(fileName, expected, StringComparison.OrdinalIgnoreCase))
                        continue;

                    coreEntry = Path.Combine(tempDir, fileName);
                    await using var output = File.Create(coreEntry);
                    if (entry.DataStream is not null)
                        await AtomicFile.CopyAsync(entry.DataStream, output, MaxCoreBytes, ct);
                    break;
                }
            }

            if (coreEntry is null || new FileInfo(coreEntry).Length == 0)
                return (false, "The archive did not contain a usable shadowsocks-go executable.");

            Directory.CreateDirectory(AppPaths.CoreDir);
            var destination = Path.Combine(AppPaths.CoreDir, Path.GetFileName(coreEntry));

            // Stage next to the old binary, prove that the new binary can report its version,
            // and only then swap it in. A malformed or truncated archive must leave the
            // working core untouched.
            var staged = OperatingSystem.IsWindows() ? destination + ".new.exe" : destination + ".new";
            try
            {
                File.Copy(coreEntry, staged, overwrite: true);
                if (!OperatingSystem.IsWindows())
                    SetExecutable(staged);

                var version = await GetVersionAsync(staged, ct);
                if (string.IsNullOrEmpty(version))
                    return (false, "The downloaded core failed its version check; the existing core was kept.");

                if (OperatingSystem.IsWindows() && IsRunningSameExecutable(destination))
                    return (false, "Stop shadowsocks-go before replacing the running core executable.");

                AtomicFile.Replace(staged, destination);
                if (!OperatingSystem.IsWindows())
                    SetExecutable(destination);
                return (true, version);
            }
            finally
            {
                try { if (File.Exists(staged)) File.Delete(staged); } catch { }
            }
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private static void SetExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }
}
