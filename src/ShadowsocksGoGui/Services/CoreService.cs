using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShadowsocksGoGui.Localization;
using ZstdSharp;

namespace ShadowsocksGoGui.Services;

public sealed class CoreRelease
{
    public string TagName { get; set; } = "";
    public string HtmlUrl { get; set; } = "";
    public string PublishedAt { get; set; } = "";
    public List<CoreAsset> Assets { get; set; } = [];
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
public sealed class CoreService : IDisposable
{
    private sealed class CoreRunState
    {
        private const int MaxRecentLines = 32;
        private readonly Lock _outputGate = new();
        private readonly Queue<string> _recentOutput = new();
        private readonly TaskCompletionSource _stdoutEof = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _stderrEof = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string ExePath { get; init; } = "";
        public Uri? CoreProxyUri { get; init; }
        public volatile bool KeepSystemProxyOnExit;
        public bool StartupDone;
        public bool ExitedFired;
        public bool Stopping;
        public bool ProxyApplied;
        public bool Disposed;

        public void RecordOutput(string line)
        {
            if (string.IsNullOrEmpty(line))
                return;
            lock (_outputGate)
            {
                _recentOutput.Enqueue(line);
                while (_recentOutput.Count > MaxRecentLines)
                    _recentOutput.Dequeue();
            }
        }

        public void SignalStdOutEof() => _stdoutEof.TrySetResult();
        public void SignalStdErrEof() => _stderrEof.TrySetResult();

        public async Task WaitForOutputDrainAsync(CancellationToken ct)
        {
            try
            {
                await Task.WhenAll(_stdoutEof.Task, _stderrEof.Task)
                    .WaitAsync(TimeSpan.FromMilliseconds(250), ct)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }
            catch (OperationCanceledException)
            {
            }
        }

        public string[] SnapshotOutput()
        {
            lock (_outputGate)
                return _recentOutput.ToArray();
        }
    }

    private readonly record struct VersionCacheKey(string FullPath, DateTime LastWriteUtc, long Length);

    private static readonly ConcurrentDictionary<VersionCacheKey, string> VersionCache = new();
    private static readonly TimeSpan FileLogRetryInterval = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly Action<SystemProxyService.ProxyEndpoint?> _applySystemProxy;
    private Process? _process;
    private CoreRunState? _runState;
    private volatile Uri? _activeHttpProxyUri;
    private readonly Queue<string> _log = new();
    private const int MaxLogLines = 2000;
    private CoreLogWriter? _fileLog;
    private bool _logToFile = true;
    private int _logRetentionDays = 30;
    private DateTime _nextFileLogRetryUtc = DateTime.MinValue;
    private bool _disposed;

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
    public event EventHandler<int?>? UnexpectedExit;

    public void ConfigureFileLogging(bool enabled, int retentionDays)
    {
        CoreLogWriter? closing = null;
        lock (_gate)
        {
            _logToFile = enabled;
            _logRetentionDays = Math.Max(0, retentionDays);
            if (!enabled || (_fileLog is not null && _fileLog.RetentionDays != _logRetentionDays))
            {
                closing = _fileLog;
                _fileLog = null;
            }
        }

        closing?.Dispose();
    }

    public void FlushFileLog()
    {
        CoreLogWriter? writer;
        lock (_gate)
            writer = _fileLog;
        writer?.Flush();
    }

    public string? CurrentCoreLogDirectory
    {
        get
        {
            lock (_gate)
                return _logToFile ? AppPaths.CoreLogsDir : null;
        }
    }

    /// <summary>Immutable snapshot of the currently running core's local HTTP proxy URI, or null.</summary>
    public Uri? ActiveHttpProxyUri => _activeHttpProxyUri;

    public void Dispose()
    {
        CoreLogWriter? writer;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            writer = _fileLog;
            _fileLog = null;
        }
        try { writer?.Dispose(); } catch { }
        try { _lifecycleGate.Dispose(); } catch { }
    }

    private CoreLogWriter? EnsureFileLog()
    {
        lock (_gate)
        {
            if (_disposed || !_logToFile)
                return null;
            if (_fileLog is not null)
                return _fileLog;
            var now = DateTime.UtcNow;
            if (now < _nextFileLogRetryUtc)
                return null;
            try
            {
                _fileLog = new CoreLogWriter(AppPaths.CoreLogsDir, _logRetentionDays);
                _nextFileLogRetryUtc = DateTime.MinValue;
                return _fileLog;
            }
            catch (Exception ex)
            {
                _nextFileLogRetryUtc = now + FileLogRetryInterval;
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
        ReadOnlySpan<string> candidates =
        [
            settings.CorePath.Trim(),
            AppPaths.BundledCorePath,
            Path.Combine(AppContext.BaseDirectory, AppPaths.CoreExecutableName),
            Path.Combine(AppContext.BaseDirectory, "core", AppPaths.CoreExecutableName),
        ];

        foreach (var candidate in candidates)
        {
            if (candidate.Length == 0)
                continue;
            try
            {
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
            catch
            {
            }
        }

        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathVar))
            return "";
        foreach (var range in pathVar.AsSpan().Split(Path.PathSeparator))
        {
            var dir = pathVar.AsSpan(range).Trim();
            if (dir.IsEmpty)
                continue;
            try
            {
                var p = Path.Combine(dir.ToString(), AppPaths.CoreExecutableName);
                if (File.Exists(p))
                    return p;
            }
            catch
            {
            }
        }
        return "";
    }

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
        VersionCacheKey? cacheKey = null;
        try
        {
            var info = new FileInfo(exePath);
            var key = new VersionCacheKey(info.FullName, info.LastWriteTimeUtc, info.Length);
            if (VersionCache.TryGetValue(key, out var cached))
                return cached;
            cacheKey = key;
        }
        catch
        {
        }

        try
        {
            var psi = CreateCoreStartInfo(exePath);
            psi.ArgumentList.Add("-version");

            using var p = Process.Start(psi);
            if (p is null)
                return "";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            var outputTask = p.StandardOutput.ReadToEndAsync(timeout.Token);
            var errTask = p.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await p.WaitForExitAsync(timeout.Token);
                var output = await outputTask;
                var err = await errTask;
                var text = string.IsNullOrWhiteSpace(output) ? err : output;
                var firstLine = text.AsSpan().Trim();
                var nl = firstLine.IndexOfAny('\r', '\n');
                if (nl >= 0)
                    firstLine = firstLine.Slice(0, nl).Trim();
                var version = firstLine.ToString();
                if (cacheKey is { } key && version.Length > 0)
                    VersionCache[key] = version;
                return version;
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                await ObserveSilentlyAsync(outputTask, errTask);
                return "";
            }
        }
        catch
        {
            return "";
        }
    }

    private static async Task ObserveSilentlyAsync(Task first, Task second)
    {
        try { await first; } catch { }
        try { await second; } catch { }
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

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var outputTask = p.StandardOutput.ReadToEndAsync(timeout.Token);
            var errorTask = p.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await p.WaitForExitAsync(timeout.Token);
                var output = await outputTask;
                var error = await errorTask;
                var text = (output + "\n" + error).Trim();
                return (p.ExitCode == 0, text.Length == 0 ? $"exit code {p.ExitCode}" : text);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                await ObserveSilentlyAsync(outputTask, errorTask);
                if (ct.IsCancellationRequested)
                    throw;
                return (false, "Configuration test timed out.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public Task<CoreRunResult> StartAsync(
        string exePath,
        string configPath,
        string logLevel,
        SystemProxyService.ProxyEndpoint? proxyEndpoint = null,
        CancellationToken ct = default,
        Uri? coreProxyUri = null)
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

        var resolvedCoreProxy = coreProxyUri;
        if (resolvedCoreProxy is null && proxyEndpoint is not null &&
            Uri.TryCreate("http://" + proxyEndpoint.Value, UriKind.Absolute, out var endpointUri))
        {
            resolvedCoreProxy = endpointUri;
        }

        return StartProcessAsync(psi, proxyEndpoint, TimeSpan.FromMilliseconds(900), ct, resolvedCoreProxy);
    }

    internal async Task<CoreRunResult> StartProcessAsync(
        ProcessStartInfo psi,
        SystemProxyService.ProxyEndpoint? proxyEndpoint = null,
        TimeSpan? startupProbeDelay = null,
        CancellationToken ct = default,
        Uri? coreProxyUri = null)
    {
        await _lifecycleGate.WaitAsync(ct);
        Process? process = null;
        CoreRunState? runState = null;
        var published = false;
        try
        {
            if (IsRunning)
                return new CoreRunResult { Success = false, Message = "Already running." };

            var fullExePath = ResolvePathSafe(psi.FileName);
            runState = new CoreRunState { ExePath = fullExePath, CoreProxyUri = coreProxyUri };
            process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var capturedProcess = process;
            var capturedState = runState;
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null)
                {
                    capturedState.SignalStdOutEof();
                    return;
                }
                capturedState.RecordOutput(e.Data);
                AppendLog(e.Data, CoreLogStream.StdOut);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null)
                {
                    capturedState.SignalStdErrEof();
                    return;
                }
                capturedState.RecordOutput(e.Data);
                AppendLog(e.Data, CoreLogStream.StdErr);
            };
            process.Exited += (_, _) => HandleProcessExited(capturedProcess, capturedState);

            if (!process.Start())
            {
                TryDisposeProcess(process, runState);
                return new CoreRunResult { Success = false, Message = "Failed to start shadowsocks-go." };
            }

            lock (_gate)
            {
                _process = process;
                _runState = runState;
                _activeHttpProxyUri = coreProxyUri;
                published = true;
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            AppendLog($"[gui] started {psi.FileName} (pid {process.Id})", fromCore: false);
            StateChanged?.Invoke(this, EventArgs.Empty);

            // Race WaitForExitAsync against the startup probe window so early crashes fail
            // immediately instead of sleeping through the full 900 ms probe delay.
            var delay = startupProbeDelay ?? TimeSpan.FromMilliseconds(900);
            using (var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                probeCts.CancelAfter(delay);
                try
                {
                    await process.WaitForExitAsync(probeCts.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Survived the startup probe window.
                }
            }

            if (TryGetExitedCode(process, out var earlyExitCode))
            {
                var earlyMessage = await BuildEarlyExitMessageAsync(earlyExitCode, runState, ct);
                FinishFailedStartup(process, runState);
                return new CoreRunResult { Success = false, Message = earlyMessage };
            }

            bool aliveBeforeProxy;
            lock (_gate)
            {
                aliveBeforeProxy = ReferenceEquals(_process, process) && !runState.ExitedFired;
                if (aliveBeforeProxy && proxyEndpoint is not null)
                    runState.ProxyApplied = true;
            }
            if (!aliveBeforeProxy)
            {
                var earlyMessage = await BuildEarlyExitMessageAsync(null, runState, ct);
                FinishFailedStartup(process, runState);
                return new CoreRunResult { Success = false, Message = earlyMessage };
            }

            _applySystemProxy(proxyEndpoint);

            bool exitedAfterProxy;
            var postProxyExitCode = -1;
            lock (_gate)
            {
                exitedAfterProxy = !ReferenceEquals(_process, process) || runState.ExitedFired;
                if (!exitedAfterProxy)
                    exitedAfterProxy = TryGetExitedCode(process, out postProxyExitCode);
                if (!exitedAfterProxy)
                    runState.StartupDone = true;
            }
            if (exitedAfterProxy)
            {
                var earlyMessage = await BuildEarlyExitMessageAsync(postProxyExitCode >= 0 ? postProxyExitCode : null, runState, ct);
                FinishFailedStartup(process, runState);
                return new CoreRunResult { Success = false, Message = earlyMessage };
            }

            return new CoreRunResult { Success = true, Message = "Running." };
        }
        catch (Exception ex)
        {
            if (process is not null)
            {
                try { process.Kill(true); } catch { }
                if (runState is not null && published)
                    FinishFailedStartup(process, runState);
                else if (runState is not null)
                    TryDisposeProcess(process, runState);
                else
                    try { process.Dispose(); } catch { }
            }
            return new CoreRunResult { Success = false, Message = ex.Message };
        }
        finally
        {
            try { _lifecycleGate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private static async Task<string> BuildEarlyExitMessageAsync(int? exitCode, CoreRunState runState, CancellationToken ct)
    {
        await runState.WaitForOutputDrainAsync(ct);
        var lines = runState.SnapshotOutput();

        var hint = CoreLogHint.FindLatest(lines);
        var prefix = exitCode is { } code
            ? $"shadowsocks-go exited immediately (code {code})"
            : "shadowsocks-go exited immediately";

        if (hint is not null)
            return $"{prefix}: {Loc.T(hint.TitleKey)} — {Loc.T(hint.DetailKey)}";

        return $"{prefix}. Check the log for details.";
    }

    private void TryDisposeProcess(Process process, CoreRunState runState)
    {
        lock (_gate)
        {
            if (runState.Disposed)
                return;
            runState.Disposed = true;
        }
        try { process.Dispose(); } catch { }
    }

    private void FinishFailedStartup(Process process, CoreRunState runState)
    {
        bool wasCurrent;
        bool shouldDisableProxy;
        bool shouldDispose;
        lock (_gate)
        {
            wasCurrent = ReferenceEquals(_process, process);
            if (wasCurrent)
            {
                _process = null;
                _runState = null;
                _activeHttpProxyUri = null;
            }
            runState.StartupDone = true;
            shouldDisableProxy = (wasCurrent || runState.ProxyApplied) && !runState.KeepSystemProxyOnExit;
            runState.ProxyApplied = false;
            shouldDispose = runState.ExitedFired || wasCurrent;
        }
        if (shouldDisableProxy)
            _applySystemProxy(null);
        if (wasCurrent)
            StateChanged?.Invoke(this, EventArgs.Empty);
        if (shouldDispose)
            TryDisposeProcess(process, runState);
    }

    private void HandleProcessExited(Process process, CoreRunState runState)
    {
        var hasCode = TryGetExitedCode(process, out var exitCode);
        AppendLog(hasCode ? $"[core] process exited (code {exitCode})" : "[core] process exited", fromCore: false);

        bool isCurrent;
        bool shouldDisableProxy;
        bool shouldDispose;
        bool isUnexpected;
        lock (_gate)
        {
            runState.ExitedFired = true;
            isCurrent = ReferenceEquals(_process, process);
            if (isCurrent)
            {
                _process = null;
                _runState = null;
                _activeHttpProxyUri = null;
            }
            shouldDisableProxy = isCurrent && !runState.KeepSystemProxyOnExit;
            if (shouldDisableProxy)
                runState.ProxyApplied = false;
            shouldDispose = runState.StartupDone && !runState.Stopping;
            isUnexpected = isCurrent && runState.StartupDone && !runState.Stopping;
        }

        if (isCurrent)
        {
            if (shouldDisableProxy)
                _applySystemProxy(null);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        if (shouldDispose)
            TryDisposeProcess(process, runState);

        if (isUnexpected)
        {
            try { UnexpectedExit?.Invoke(this, hasCode ? exitCode : null); }
            catch (Exception ex) { Diag.Exception("CoreService.UnexpectedExit", ex); }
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
        }
    }

    public async Task StopAsync(bool keepSystemProxy = false)
    {
        try
        {
            await _lifecycleGate.WaitAsync();
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        try
        {
            Process? p;
            CoreRunState? state;
            lock (_gate)
            {
                p = _process;
                state = _runState;
                if (state is not null)
                {
                    state.KeepSystemProxyOnExit = keepSystemProxy;
                    state.Stopping = true;
                    state.ProxyApplied = false;
                }
                _process = null;
                _runState = null;
                _activeHttpProxyUri = null;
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
                if (state is not null)
                    TryDisposeProcess(p, state);
                else
                    try { p.Dispose(); } catch { }
                if (!keepSystemProxy)
                    _applySystemProxy(null);
                FlushFileLog();
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            try { _lifecycleGate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    public void ClearLog()
    {
        lock (_gate) _log.Clear();
    }

    public void AppendGuiLog(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
            AppendLog("[gui] " + message, fromCore: false);
    }

    private void AppendLog(string line, CoreLogStream stream = CoreLogStream.StdOut, bool fromCore = true)
    {
        var stamped = $"{DateTime.Now:HH:mm:ss} {PrivacyText.RedactLogLine(line)}";
        lock (_gate)
        {
            _log.Enqueue(stamped);
            while (_log.Count > MaxLogLines)
                _log.Dequeue();
        }
        try
        {
            LogLine?.Invoke(this, stamped);
        }
        catch (Exception ex)
        {
            Diag.Exception("CoreService.LogLine", ex);
        }

        var fileLog = EnsureFileLog();
        fileLog?.Enqueue(stream, fromCore ? line : $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}");
    }

    // -----------------------------------------------------------------------
    // Updates
    // -----------------------------------------------------------------------

    private static bool SupportsX86_64_V3 =>
        Avx2.IsSupported && Bmi1.IsSupported && Bmi2.IsSupported && Fma.IsSupported && Lzcnt.IsSupported;

    public static string PlatformAssetSuffix()
    {
        var arch = RuntimeInformation.ProcessArchitecture;
        if (OperatingSystem.IsWindows())
            return arch switch
            {
                Architecture.Arm64 => "windows-arm64.tar.zst",
                Architecture.X64 => SupportsX86_64_V3 ? "windows-x86-64-v3.tar.zst" : "windows-x86-64-v2.tar.zst",
                _ => "",
            };
        if (OperatingSystem.IsMacOS())
            return arch switch
            {
                Architecture.Arm64 => "macos-arm64.tar.zst",
                Architecture.X64 => "macos-x86-64-v3.tar.zst",
                _ => "",
            };
        if (OperatingSystem.IsLinux())
        {
            if (arch == Architecture.Arm64) return "linux-arm64.tar.zst";
            if (arch == Architecture.X64)
            {
                var level = SupportsX86_64_V3 ? "v3" : "v2";
                return IsMusl() ? $"linux-x86-64-{level}.tar.zst" : $"linux-glibc-x86-64-{level}.tar.zst";
            }
            return "";
        }
        return "";
    }

    private static bool IsMusl()
    {
        try
        {
            ReadOnlySpan<string> dirs = ["/lib", "/usr/lib", "/usr/local/lib"];
            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir))
                    if (Path.GetFileName(f.AsSpan()).StartsWith("ld-musl-", StringComparison.Ordinal))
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
            var json = await SafeHttp.GetStringAsync(
                "https://api.github.com/repos/database64128/shadowsocks-go/releases/latest",
                ct,
                timeout: TimeSpan.FromSeconds(20),
                accept: "application/vnd.github+json");
            return ParseLatestRelease(json, currentVersion);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Diag.Exception("CoreService.CheckLatestRelease", ex);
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
                if (a.ValueKind != JsonValueKind.Object)
                    continue;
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
        var match = suffix.Length > 0
            ? release.Assets.FirstOrDefault(a => a.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            : null;
        if (match is null && suffix.Contains("x86-64-v3", StringComparison.Ordinal))
        {
            var fallbackSuffix = suffix.Replace("x86-64-v3", "x86-64-v2", StringComparison.Ordinal);
            match = release.Assets.FirstOrDefault(a => a.Name.EndsWith(fallbackSuffix, StringComparison.OrdinalIgnoreCase));
        }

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

        release.HasUpdate = AppUpdateService.IsNewer(release.TagName, currentVersion);
        return release;
    }

    internal static async Task<(bool Ok, string Error)> VerifyArchiveAsync(
        CoreRelease release, string archivePath, CancellationToken ct = default)
    {
        var size = new FileInfo(archivePath).Length;
        var actual = await AtomicFile.ComputeSha256Async(archivePath, ct);
        return VerifyArchiveDigest(release, size, actual);
    }

    private static (bool Ok, string Error) VerifyArchiveDigest(CoreRelease release, long downloadedSize, string actualSha256)
    {
        if (release.AssetSize > 0 && downloadedSize != release.AssetSize)
            return (false, $"Downloaded size mismatch ({downloadedSize} != {release.AssetSize}).");

        if (string.IsNullOrWhiteSpace(release.AssetDigest))
        {
            Diag.Log("CoreService: no SHA-256 digest available for this asset, refusing to install");
            return (false, "Release asset SHA-256 digest is missing; refusing to install unverified core.");
        }

        if (!AtomicFile.MatchesSha256(actualSha256, release.AssetDigest))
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
        AppPaths.RestrictDirectory(tempDir);
        var archivePath = Path.Combine(tempDir, "core.tar.zst");

        Directory.CreateDirectory(AppPaths.CoreDir);
        var destination = AppPaths.BundledCorePath;
        var uniqueSuffix = "." + Guid.NewGuid().ToString("N") + ".new";
        var staged = OperatingSystem.IsWindows() ? destination + uniqueSuffix + ".exe" : destination + uniqueSuffix;

        try
        {
            long downloaded;
            string actualSha256;
            using (var response = await SafeHttp.SendAsync(
                       release.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct, TimeSpan.FromMinutes(10)))
            {
                if (response.Content.Headers.ContentLength is > MaxArchiveBytes)
                    return (false, $"Core archive exceeds the {MaxArchiveBytes / (1024 * 1024)} MB limit.");
                var total = response.Content.Headers.ContentLength ?? release.AssetSize;
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var target = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
                (downloaded, actualSha256) = await AtomicFile.CopyAndHashSha256Async(source, target, MaxArchiveBytes, total, progress, ct);
            }

            var (verified, verifyError) = VerifyArchiveDigest(release, downloaded, actualSha256);
            if (!verified)
                return (false, verifyError);

            // Stream-extract directly to the staged file next to the target binary (eliminates extra copy).
            long extractedBytes = 0;
            var foundCore = false;
            await using (var compressed = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var decompressor = new DecompressionStream(compressed))
            await using (var bounded = new BoundedReadStream(decompressor, MaxArchiveBytes, leaveOpen: true))
            using (var reader = new TarReader(bounded))
            {
                var expected = OperatingSystem.IsWindows() ? "shadowsocks-go.exe" : "shadowsocks-go";
                TarEntry? entry;
                while ((entry = await reader.GetNextEntryAsync(copyData: false, ct)) is not null)
                {
                    if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                        continue;
                    if (!Path.GetFileName(entry.Name.AsSpan()).Equals(expected, StringComparison.OrdinalIgnoreCase))
                        continue;

                    await using var output = new FileStream(staged, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
                    if (entry.DataStream is not null)
                        extractedBytes = await AtomicFile.CopyAsync(entry.DataStream, output, MaxCoreBytes, ct);
                    foundCore = true;
                    break;
                }
            }

            if (!foundCore || extractedBytes == 0)
                return (false, "The archive did not contain a usable shadowsocks-go executable.");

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
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Diag.Exception("CoreService.DownloadCore", ex);
            return (false, ex.Message);
        }
        finally
        {
            try { if (File.Exists(staged)) File.Delete(staged); } catch { }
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
