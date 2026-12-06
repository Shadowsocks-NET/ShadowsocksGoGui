using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ShadowsocksGoGui.Services;

/// <summary>
/// Keeps one GUI process per user session. A second launch asks the first instance
/// to show its main window instead of starting a second core process.
/// </summary>
public static class SingleInstanceService
{
    private static readonly object Gate = new();
    private static Mutex? _mutex;
    private static Thread? _listener;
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
                using var client = new NamedPipeClientStream(".", _name, PipeDirection.Out);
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
        if (!OperatingSystem.IsWindows() || _listener is not null)
            return;
        lock (Gate)
        {
            if (_listener is not null)
                return;
            _listener = new Thread(ListenLoop)
            {
                IsBackground = true,
                Name = "ShadowsocksGoGui-SingleInstance",
            };
            _listener.Start();
        }
    }

    public static event EventHandler? ActivationRequested
    {
        add
        {
            lock (Gate)
            {
                _activationRequested += value;
                if (_activationPending)
                {
                    _activationPending = false;
                    value?.Invoke(null, EventArgs.Empty);
                }
            }
        }
        remove
        {
            lock (Gate)
                _activationRequested -= value;
        }
    }

    public static void Release()
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        try { _mutex?.Dispose(); } catch { }
        _mutex = null;
    }

    private static void ListenLoop()
    {
        while (true)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    _name,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.CurrentUserOnly);
                server.WaitForConnection();
                _ = server.ReadByte();

                lock (Gate)
                {
                    if (_activationRequested is { } handler)
                        handler(null, EventArgs.Empty);
                    else
                        _activationPending = true;
                }
            }
            catch
            {
                Thread.Sleep(200);
            }
        }
    }

    private static string BuildName()
    {
        using var process = Process.GetCurrentProcess();
        // Do not put the Windows account name in a world-enumerable pipe name.
        var userHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName)))[..12];
        return $"ShadowsocksGoGui-{userHash}-{process.SessionId}";
    }
}
