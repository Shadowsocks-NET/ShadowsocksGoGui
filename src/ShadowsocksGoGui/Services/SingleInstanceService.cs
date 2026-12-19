using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ShadowsocksGoGui.Services;

/// <summary>
/// Keeps one GUI process per user session. A second launch asks the first instance
/// to show its main window instead of starting a second core process.
/// </summary>
public static class SingleInstanceService
{
    private static readonly object Gate = new();
    private static Mutex? _mutex;
    private static CancellationTokenSource? _listenerCts;
    private static Task? _listenerTask;
    private static string _name = "";
    private static EventHandler? _activationRequested;
    private static bool _activationPending;

    public static bool TryAcquire()
    {
        if (!OperatingSystem.IsWindows())
            return true;

        _name = BuildName();
        _mutex = new Mutex(true, @"Local\" + _name, out var createdNew);
        if (createdNew)
            return true;

        _mutex.Dispose();
        _mutex = null;
        return false;
    }

    /// <summary>Signals the already-running instance to show its window.</summary>
    public static bool NotifyExistingInstance()
    {
        if (!OperatingSystem.IsWindows() || _name.Length == 0)
            return false;

        for (var attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(
                    ".", _name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                client.Connect(150);
                client.WriteByte(1);
                client.Flush();
                return true;
            }
            catch (IOException)
            {
                Thread.Sleep(100);
            }
            catch
            {
                Thread.Sleep(100);
            }
        }
        return false;
    }

    public static void StartListening()
    {
        if (!OperatingSystem.IsWindows() || _name.Length == 0)
            return;
        lock (Gate)
        {
            if (_listenerTask is not null)
                return;
            _listenerCts = new CancellationTokenSource();
            var ct = _listenerCts.Token;
            _listenerTask = Task.Run(() => ListenLoopAsync(ct), ct);
        }
    }

    public static event EventHandler? ActivationRequested
    {
        add
        {
            var invokeNow = false;
            lock (Gate)
            {
                _activationRequested += value;
                if (_activationPending && value is not null)
                {
                    _activationPending = false;
                    invokeNow = true;
                }
            }
            if (invokeNow)
                value?.Invoke(null, EventArgs.Empty);
        }
        remove
        {
            lock (Gate)
                _activationRequested -= value;
        }
    }

    public static void Release()
    {
        CancellationTokenSource? cts;
        lock (Gate)
        {
            cts = _listenerCts;
            _listenerCts = null;
            _listenerTask = null;
        }
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }

        try { _mutex?.ReleaseMutex(); } catch { }
        try { _mutex?.Dispose(); } catch { }
        _mutex = null;
    }

    private static async Task ListenLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[1];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    _name,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    _ = await server.ReadAsync(buffer.AsMemory(0, 1), readCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Stalled peer: drop the connection instead of wedging the pipe instance.
                    continue;
                }

                EventHandler? handler;
                lock (Gate)
                {
                    handler = _activationRequested;
                    if (handler is null)
                        _activationPending = true;
                }
                handler?.Invoke(null, EventArgs.Empty);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                try { await Task.Delay(200, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private static string BuildName()
    {
        using var process = Process.GetCurrentProcess();
        var identity = Environment.UserName.ToUpperInvariant();
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var current = WindowsIdentity.GetCurrent();
                if (current.User?.Value is { Length: > 0 } sid)
                    identity = sid;
            }
            catch
            {
            }
        }
        // Do not put the Windows account name in a world-enumerable pipe name.
        var userHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..12];
        return $"ShadowsocksGoGui-{userHash}-{process.SessionId}";
    }
}
