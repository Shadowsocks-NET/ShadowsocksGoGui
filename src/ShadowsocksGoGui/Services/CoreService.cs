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
    public long AssetSize { get; set; }
    public bool HasUpdate { get; set; }
}

public sealed class CoreAsset
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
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
    private readonly object _gate = new();
    private Process? _process;
    private volatile bool _keepSystemProxyOnExit;
    private readonly List<string> _log = new();
    private const int MaxLogLines = 2000;

    /// <summary>Upper bound for a downloaded core archive; the real one is ~10 MB.</summary>
    private const long MaxArchiveBytes = 512L * 1024 * 1024;

    /// <summary>Upper bound for the extracted executable; the real one is ~30 MB.</summary>
    private const long MaxCoreBytes = 256L * 1024 * 1024;

    public event EventHandler<string>? LogLine;
    public event EventHandler? StateChanged;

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

    public async Task<CoreRunResult> StartAsync(string exePath, string configPath, string logLevel, SystemProxyService.ProxyEndpoint? proxyEndpoint = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return new CoreRunResult { Success = false, Message = "shadowsocks-go executable not found. Set its path in Settings." };
        if (IsRunning)
            return new CoreRunResult { Success = false, Message = "Already running." };

        _keepSystemProxyOnExit = false;
        var psi = CreateCoreStartInfo(exePath);
        psi.ArgumentList.Add("-confPath");
        psi.ArgumentList.Add(configPath);
        psi.ArgumentList.Add("-zapConf");
        psi.ArgumentList.Add("console-nocolor");
        psi.ArgumentList.Add("-logLevel");
        psi.ArgumentList.Add(string.IsNullOrWhiteSpace(logLevel) ? "warn" : logLevel);

        Process? process = null;
        try
        {
            process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) AppendLog(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) AppendLog(e.Data); };
            process.Exited += (_, _) =>
            {
                AppendLog($"[core] process exited (code {process.ExitCode})");
                if (!_keepSystemProxyOnExit)
                    SystemProxyService.Disable();
                StateChanged?.Invoke(this, EventArgs.Empty);
            };

            if (!process.Start())
                return new CoreRunResult { Success = false, Message = "Failed to start shadowsocks-go." };

            lock (_gate)
            {
                _process = process;
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            AppendLog($"[gui] started {exePath} (pid {process.Id})");
            StateChanged?.Invoke(this, EventArgs.Empty);

            await Task.Delay(900, ct);
            if (process.HasExited)
            {
                var code = process.ExitCode;
                lock (_gate)
                {
                    if (ReferenceEquals(_process, process))
                        _process = null;
                }
                StateChanged?.Invoke(this, EventArgs.Empty);
                return new CoreRunResult
                {
                    Success = false,
                    Message = $"shadowsocks-go exited immediately (code {code}). Check the log for details.",
                };
            }

            if (proxyEndpoint is null)
                SystemProxyService.Disable();
            else
                SystemProxyService.Enable(proxyEndpoint);
            if (process.HasExited)
            {
                SystemProxyService.Disable();
                return new CoreRunResult
                {
                    Success = false,
                    Message = $"shadowsocks-go exited immediately (code {process.ExitCode}). Check the log for details.",
                };
            }

            return new CoreRunResult { Success = true, Message = "Running." };
        }
        catch (Exception ex)
        {
            try { process?.Kill(true); } catch { }
            return new CoreRunResult { Success = false, Message = ex.Message };
        }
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
            AppendLog("[gui] core killed during shutdown");
        }
        catch
        {
            // The process may have exited between the check and the kill.
        }
    }

    public async Task StopAsync(bool keepSystemProxy = false)
    {
        _keepSystemProxyOnExit = keepSystemProxy;
        Process? p;
        lock (_gate) p = _process;
        if (p is null || p.HasExited)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_process, p))
                    _process = null;
            }
            if (!keepSystemProxy)
                SystemProxyService.Disable();
            return;
        }

        try
        {
            AppendLog("[gui] stopping core");
            p.Kill(true);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            try { await p.WaitForExitAsync(cts.Token); } catch { }
        }
        catch (Exception ex)
        {
            AppendLog("[gui] stop failed: " + ex.Message);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_process, p))
                    _process = null;
            }
            if (!keepSystemProxy)
                SystemProxyService.Disable();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ClearLog()
    {
        lock (_gate) _log.Clear();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AppendLog(string line)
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
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var release = new CoreRelease
            {
                TagName = root.GetProperty("tag_name").GetString() ?? "",
                HtmlUrl = root.GetProperty("html_url").GetString() ?? "",
                PublishedAt = root.GetProperty("published_at").GetString() ?? "",
            };

            if (root.TryGetProperty("assets", out var assets))
            {
                foreach (var a in assets.EnumerateArray())
                {
                    release.Assets.Add(new CoreAsset
                    {
                        Name = a.GetProperty("name").GetString() ?? "",
                        Url = a.GetProperty("browser_download_url").GetString() ?? "",
                        Size = a.GetProperty("size").GetInt64(),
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
        catch
        {
            return null;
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
                var total = response.Content.Headers.ContentLength ?? release.AssetSize;
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var target = File.Create(archivePath);
                var buffer = new byte[81920];
                long received = 0;
                while (true)
                {
                    var read = await source.ReadAsync(buffer, ct);
                    if (read == 0) break;
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                    received += read;
                    progress?.Report((received, total));
                }
            }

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
