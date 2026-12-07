using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using ShadowsocksGoGui.Models;

#pragma warning disable CA1416 // Every registry and WinINET call is guarded by OperatingSystem.IsWindows().

namespace ShadowsocksGoGui.Services;

/// <summary>
/// Mirrors the active core's local HTTP/SOCKS5 listener into the Windows per-user
/// Internet Settings proxy, and restores the previous settings when the core stops.
/// </summary>
public static class SystemProxyService
{
    private const string InternetSettingsKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const int InternetOptionRefresh = 37;
    private const int InternetOptionSettingsChanged = 39;

    private static readonly object Gate = new();
    private static ProxySnapshot? _snapshot;
    private static bool _active;

    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>True after this process successfully wrote its proxy settings.</summary>
    public static bool IsActive
    {
        get
        {
            lock (Gate)
                return _active;
        }
    }

    static SystemProxyService()
    {
        if (IsSupported)
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Disable();
    }

    public sealed record ProxyEndpoint(string Value, string Description);

    /// <summary>
    /// Picks a local listener that WinINET can use: HTTP first, then SOCKS5.
    /// The value is kept in the simple "host:port" form when HTTP is available because
    /// Windows Settings cannot edit the advanced per-protocol syntax.
    /// Returns null when the profile has no usable listener.
    /// </summary>
    public static ProxyEndpoint? ResolveEndpoint(ConfigFile? config)
    {
        if (config is null)
            return null;

        var http = FindListener(config, Protocols.Http);
        if (http is { } httpListener)
            return new ProxyEndpoint(
                httpListener.Address,
                $"HTTP {httpListener.ServerName} {httpListener.Address}");

        var socks = FindListener(config, Protocols.Socks5);
        if (socks is { } socksListener)
            return new ProxyEndpoint(
                $"socks={socksListener.Address}",
                $"SOCKS5 {socksListener.ServerName} {socksListener.Address}");

        Diag.Log("SystemProxy: current profile has no usable local HTTP/SOCKS5 listener");
        return null;
    }

    /// <summary>
    /// The local HTTP listener as an explicit proxy URI for <see cref="CoreWebProxy"/>,
    /// or null when none is usable. SOCKS5 is deliberately not offered here: .NET's
    /// HttpClient proxy support only covers HTTP CONNECT.
    /// </summary>
    public static Uri? ResolveHttpProxyUri(ConfigFile? config)
    {
        if (config is null || FindListener(config, Protocols.Http) is not { } listener)
            return null;
        return Uri.TryCreate("http://" + listener.Address, UriKind.Absolute, out var uri) ? uri : null;
    }

    /// <summary>Enables the system proxy for the endpoint, keeping the first snapshot for restoration.</summary>
    public static void Enable(ProxyEndpoint? endpoint)
    {
        if (!IsSupported || endpoint is null)
            return;

        lock (Gate)
        {
            _active = false;
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(InternetSettingsKeyPath, true);
                if (key is null)
                    return;

                _snapshot ??= ProxySnapshot.Capture(key);
                var alreadyEnabled = key.GetValue("ProxyEnable") is int enabled && enabled == 1;
                var currentServer = key.GetValue("ProxyServer") as string;
                var autoDetectEnabled = key.GetValue("AutoDetect") is int autoDetect && autoDetect != 0;
                if (alreadyEnabled &&
                    string.Equals(currentServer, endpoint.Value, StringComparison.Ordinal) &&
                    key.GetValue("AutoConfigURL") is null &&
                    !autoDetectEnabled &&
                    key.GetValue("ProxyOverride") is string { Length: > 0 })
                {
                    _active = true;
                    return;
                }

                key.SetValue("ProxyServer", endpoint.Value, RegistryValueKind.String);
                if (key.GetValue("ProxyOverride") is not string { Length: > 0 })
                    key.SetValue("ProxyOverride", "<local>", RegistryValueKind.String);
                // A PAC script takes precedence over ProxyServer; remove it while our proxy is active.
                key.DeleteValue("AutoConfigURL", false);
                key.SetValue("AutoDetect", 0, RegistryValueKind.DWord);
                key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
                NotifySettingsChanged();
                _active = true;
                Diag.Log($"SystemProxy: enabled {endpoint.Description} ({endpoint.Value})");
            }
            catch (Exception ex)
            {
                _active = false;
                Diag.Exception("SystemProxy.Enable", ex);
            }
        }
    }

    /// <summary>Restores the proxy settings captured before the first enable.</summary>
    public static void Disable()
    {
        if (!IsSupported)
            return;

        lock (Gate)
        {
            _active = false;
            if (_snapshot is not { } snapshot)
                return;

            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKeyPath, true);
                if (key is null)
                    return;

                snapshot.Restore(key);
                _snapshot = null;
                Diag.Log("SystemProxy: restored previous settings");
                NotifySettingsChanged();
            }
            catch (Exception ex)
            {
                Diag.Exception("SystemProxy.Disable", ex);
            }
        }
    }

    private sealed record Listener(string ServerName, string Address);

    private static Listener? FindListener(ConfigFile config, string protocol)
    {
        foreach (var server in config.Servers)
        {
            if (!string.Equals(server.Protocol, protocol, StringComparison.OrdinalIgnoreCase))
                continue;
            if (protocol == Protocols.Http && (server.Http.EnableTls || server.Http.EnableBasicAuth))
                continue;
            if (protocol == Protocols.Socks5 && server.Socks5.EnableUserPassAuth)
                continue;

            foreach (var address in TcpAddresses(server))
                if (TryFormatAddress(address, out var formatted))
                    return new Listener(server.Name, formatted);
        }
        return null;
    }

    private static IEnumerable<string> TcpAddresses(ServerConfig server)
    {
        foreach (var listener in server.TcpListeners)
        {
            if (listener.Network.StartsWith("tcp", StringComparison.OrdinalIgnoreCase))
                yield return listener.Address;
        }
        if (server.EnableTcp && !string.IsNullOrWhiteSpace(server.Listen))
            yield return server.Listen;
    }

    private static bool TryFormatAddress(string? address, out string formatted)
    {
        formatted = "";
        if (string.IsNullOrWhiteSpace(address))
            return false;

        var (host, portText) = SplitHostPort(address.Trim());
        if (!int.TryParse(portText, out var port) || port is < 1 or > 65535)
            return false;
        if (host.Length == 0 || host is "0.0.0.0" or "::" or "[::]" or "*")
            host = "127.0.0.1";
        if (host.Contains(':') && !host.StartsWith('['))
            host = $"[{host}]";
        formatted = $"{host}:{port}";
        return true;
    }

    private static (string Host, string Port) SplitHostPort(string address)
    {
        if (address.StartsWith(':'))
            return ("127.0.0.1", address[1..]);
        if (address.StartsWith('['))
        {
            var end = address.IndexOf(']');
            if (end > 0 && address.Length > end + 1 && address[end + 1] == ':')
                return (address[..(end + 1)], address[(end + 2)..]);
            return (address, "");
        }

        var lastColon = address.LastIndexOf(':');
        if (lastColon <= 0)
            return (address, "");
        return (address[..lastColon], address[(lastColon + 1)..]);
    }

    private static void NotifySettingsChanged()
    {
        var changed = InternetSetOption(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0);
        var refreshed = InternetSetOption(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0);
        if (!changed || !refreshed)
            Diag.Log($"SystemProxy: InternetSetOption failed (changed={changed}, refreshed={refreshed}, error={Marshal.GetLastWin32Error()})");
    }

    [DllImport("wininet.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

    private sealed record ProxySnapshot(
        int ProxyEnable,
        string? ProxyServer,
        string? ProxyOverride,
        string? AutoConfigUrl,
        int? AutoDetect)
    {
        public static ProxySnapshot Capture(RegistryKey key) => new(
            key.GetValue("ProxyEnable") is int proxyEnable ? proxyEnable : 0,
            key.GetValue("ProxyServer") as string,
            key.GetValue("ProxyOverride") as string,
            key.GetValue("AutoConfigURL") as string,
            key.GetValue("AutoDetect") is int autoDetect ? autoDetect : null);

        public void Restore(RegistryKey key)
        {
            key.SetValue("ProxyEnable", ProxyEnable, RegistryValueKind.DWord);
            RestoreString(key, "ProxyServer", ProxyServer);
            RestoreString(key, "ProxyOverride", ProxyOverride);
            RestoreString(key, "AutoConfigURL", AutoConfigUrl);
            if (AutoDetect is { } autoDetect)
                key.SetValue("AutoDetect", autoDetect, RegistryValueKind.DWord);
            else
                key.DeleteValue("AutoDetect", false);
        }

        private static void RestoreString(RegistryKey key, string name, string? value)
        {
            if (value is null)
                key.DeleteValue(name, false);
            else
                key.SetValue(name, value, RegistryValueKind.String);
        }
    }
}

#pragma warning restore CA1416
