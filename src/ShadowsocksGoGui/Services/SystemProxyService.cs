using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using ShadowsocksGoGui.Models;

#pragma warning disable CA1416 // Every registry and WinINET call is guarded by OperatingSystem.IsWindows().

namespace ShadowsocksGoGui.Services;

/// <summary>
/// Mirrors the active core's local HTTP listener into the Windows per-user
/// Internet Settings proxy, and restores the previous settings when the core stops.
/// SOCKS5 is not written to Windows Settings because its simple proxy editor only
/// understands a single host:port HTTP proxy.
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

    /// <summary>Optional provider for the user's custom ProxyOverride bypass list.</summary>
    public static Func<string?>? BypassProvider { get; set; }

    /// <summary>Normalizes a user-edited bypass list into WinINET's semicolon-separated format.</summary>
    public static string NormalizeBypassList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parts = new List<string>();
        foreach (var token in raw.Split([';', ',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token.Length > 0 && seen.Add(token))
                parts.Add(token);
        }
        return string.Join(';', parts);
    }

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
    /// Picks the local HTTP listener that WinINET can use. Windows Settings only
    /// supports a single HTTP proxy in "host:port" form, so SOCKS5 listeners are
    /// intentionally ignored and the advanced per-protocol syntax is never written.
    /// Returns null when the profile has no usable HTTP listener.
    /// </summary>
    public static ProxyEndpoint? ResolveEndpoint(ConfigFile? config)
    {
        if (config is null)
            return null;
        if (FindHttpListener(config) is not { } httpListener)
        {
            Diag.Log("SystemProxy: current profile has no usable local HTTP listener");
            return null;
        }

        return new ProxyEndpoint(
            httpListener.Address,
            $"HTTP {httpListener.ServerName} {httpListener.Address}");
    }

    /// <summary>
    /// The local HTTP listener as an explicit proxy URI for <see cref="CoreWebProxy"/>,
    /// or null when none is usable. SOCKS5 is deliberately not offered here: .NET's
    /// HttpClient proxy support only covers HTTP CONNECT.
    /// </summary>
    public static Uri? ResolveHttpProxyUri(ConfigFile? config)
    {
        if (config is null || FindHttpListener(config) is not { } listener)
            return null;
        return Uri.TryCreate("http://" + listener.Address, UriKind.Absolute, out var uri) ? uri : null;
    }

    /// <summary>
    /// The Windows per-user system proxy currently in effect (for example a corporate proxy
    /// or another local proxy client the user started), or null when no proxy applies.
    /// Used as a fallback when the core has no usable HTTP listener: v1.5.0 sent GUI
    /// requests direct in that case, which broke updates on networks where GitHub is only
    /// reachable through the system proxy.
    /// </summary>
    public static Uri? ResolveSystemProxyUri(Uri destination)
    {
        if (!IsSupported)
        {
            // Linux/macOS: honour HTTP_PROXY / HTTPS_PROXY like HttpClient's default proxy does.
            try
            {
                var proxy = System.Net.Http.HttpClient.DefaultProxy.GetProxy(destination);
                return proxy is not null && proxy != destination ? proxy : null;
            }
            catch
            {
                return null;
            }
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKeyPath, false);
            if (key is null)
                return null;
            var enabled = key.GetValue("ProxyEnable") is int proxyEnable && proxyEnable != 0;
            var server = key.GetValue("ProxyServer") as string;
            var bypass = key.GetValue("ProxyOverride") as string;
            return SelectProxy(enabled, server, bypass, destination);
        }
        catch (Exception ex)
        {
            Diag.Exception("SystemProxy.ResolveSystemProxyUri", ex);
            return null;
        }
    }

    /// <summary>
    /// Applies WinINET's per-user proxy rules: ProxyEnable gates ProxyServer, ProxyServer is
    /// either a single "host:port" for every protocol or a per-protocol list
    /// ("http=host:port;https=host:port;..."), and ProxyOverride lists ";"-separated hosts,
    /// wildcards or "&lt;local&gt;" that bypass the proxy.
    /// </summary>
    public static Uri? SelectProxy(bool enabled, string? proxyServer, string? proxyOverride, Uri destination)
    {
        if (!enabled || string.IsNullOrWhiteSpace(proxyServer) || destination is null)
            return null;
        if (IsProxyOverridden(proxyOverride, destination.Host))
            return null;

        var scheme = destination.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            ? "https"
            : "http";
        var entry = PickProxyServer(proxyServer, scheme);
        if (entry is null)
            return null;

        var text = entry.Contains("://", StringComparison.Ordinal) ? entry : "http://" + entry;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
            return null;
        // Reject portless garbage when the entry did not include an explicit scheme/port.
        if (!entry.Contains("://", StringComparison.Ordinal) && uri.IsDefaultPort && !entry.EndsWith(":80", StringComparison.Ordinal))
            return null;
        return uri;
    }

    private static string? PickProxyServer(string proxyServer, string scheme)
    {
        var trimmed = proxyServer.Trim();
        if (!trimmed.Contains('='))
            return trimmed.Length > 0 ? trimmed : null;

        foreach (var part in trimmed.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = part.IndexOf('=');
            if (equals <= 0)
                continue;
            var protocol = part[..equals].Trim();
            var value = part[(equals + 1)..].Trim();
            if (value.Length == 0)
                continue;
            if (string.Equals(protocol, scheme, StringComparison.OrdinalIgnoreCase))
                return value;
        }
        // WinINET treats a missing per-protocol entry as "direct", not as http=.
        return null;
    }

    private static bool IsProxyOverridden(string? proxyOverride, string host)
    {
        if (host.Length == 0)
            return true;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            (System.Net.IPAddress.TryParse(host, out var address) && System.Net.IPAddress.IsLoopback(address)))
            return true;
        if (string.IsNullOrWhiteSpace(proxyOverride))
            return false;

        foreach (var raw in proxyOverride.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Equals("<local>", StringComparison.OrdinalIgnoreCase))
            {
                // WinINET: plain host names (no dot) are local; *.lan style entries are explicit.
                if (!host.Contains('.'))
                    return true;
                continue;
            }
            if (WildcardMatch(raw, host))
                return true;
        }
        return false;
    }

    private static bool WildcardMatch(string pattern, string value)
    {
        var p = 0;
        var v = 0;
        var star = -1;
        var mark = 0;
        while (v < value.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' ||
                char.ToLowerInvariant(pattern[p]) == char.ToLowerInvariant(value[v])))
            {
                p++;
                v++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = v;
            }
            else if (star >= 0)
            {
                p = star + 1;
                v = ++mark;
            }
            else
            {
                return false;
            }
        }
        while (p < pattern.Length && pattern[p] == '*')
            p++;
        return p == pattern.Length;
    }

    private static string SnapshotFilePath => Path.Combine(AppPaths.DataRoot, "system-proxy.snapshot.json");

    /// <summary>
    /// If a previous run crashed or was force-killed while the system proxy was active,
    /// restores the saved pre-enable proxy settings so the user is not stuck offline.
    /// </summary>
    public static void RestoreOrphanedSnapshot()
    {
        if (!IsSupported)
            return;

        lock (Gate)
        {
            if (_snapshot is not null || _active)
                return;
            var snapshot = LoadPersistedSnapshot();
            if (snapshot is null)
                return;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKeyPath, true);
                if (key is null)
                    return;
                snapshot.Restore(key);
                DeletePersistedSnapshot();
                NotifySettingsChanged();
                Diag.Log("SystemProxy: restored orphaned proxy snapshot from previous crash");
            }
            catch (Exception ex)
            {
                Diag.Exception("SystemProxy.RestoreOrphanedSnapshot", ex);
            }
        }
    }

    private static ProxySnapshot? LoadPersistedSnapshot()
    {
        try
        {
            var path = SnapshotFilePath;
            if (!File.Exists(path))
                return null;
            return JsonSerializer.Deserialize<ProxySnapshot>(File.ReadAllText(path));
        }
        catch
        {
            return null;
        }
    }

    private static void SavePersistedSnapshot(ProxySnapshot snapshot)
    {
        try
        {
            var path = SnapshotFilePath;
            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(snapshot), keepBackup: false);
            AppPaths.RestrictFile(path);
        }
        catch (Exception ex)
        {
            Diag.Exception("SystemProxy.SaveSnapshot", ex);
        }
    }

    private static void DeletePersistedSnapshot()
    {
        try
        {
            var path = SnapshotFilePath;
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
        }
    }

    /// <summary>Enables the system proxy for the endpoint, keeping the first snapshot for restoration.</summary>
    public static void Enable(ProxyEndpoint? endpoint, string? customBypass = null)
    {
        if (!IsSupported)
            return;
        if (endpoint is null)
        {
            Disable();
            return;
        }

        var desiredBypass = NormalizeBypassList(customBypass ?? BypassProvider?.Invoke());

        lock (Gate)
        {
            _active = false;
            RegistryKey? key = null;
            var wroteAny = false;
            try
            {
                key = Registry.CurrentUser.CreateSubKey(InternetSettingsKeyPath, true);
                if (key is null)
                    return;

                if (_snapshot is null)
                {
                    _snapshot = LoadPersistedSnapshot() ?? ProxySnapshot.Capture(key);
                    SavePersistedSnapshot(_snapshot);
                }

                var alreadyEnabled = key.GetValue("ProxyEnable") is int enabled && enabled == 1;
                var currentServer = key.GetValue("ProxyServer") as string;
                var currentOverride = key.GetValue("ProxyOverride") as string;
                var autoDetectEnabled = key.GetValue("AutoDetect") is int autoDetect && autoDetect != 0;
                var targetOverride = desiredBypass.Length > 0
                    ? desiredBypass
                    : !string.IsNullOrEmpty(currentOverride) ? currentOverride : "<local>";
                if (alreadyEnabled &&
                    string.Equals(currentServer, endpoint.Value, StringComparison.Ordinal) &&
                    string.Equals(currentOverride, targetOverride, StringComparison.Ordinal) &&
                    key.GetValue("AutoConfigURL") is null &&
                    !autoDetectEnabled)
                {
                    _active = true;
                    return;
                }

                wroteAny = true;
                key.SetValue("ProxyServer", endpoint.Value, RegistryValueKind.String);
                key.SetValue("ProxyOverride", targetOverride, RegistryValueKind.String);
                // A PAC script takes precedence over ProxyServer; remove it while our proxy is active.
                key.DeleteValue("AutoConfigURL", false);
                key.SetValue("AutoDetect", 0, RegistryValueKind.DWord);
                key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
                NotifySettingsChanged();
                _active = true;
                Diag.Log($"SystemProxy: enabled {endpoint.Description} ({endpoint.Value}) bypass='{targetOverride}'");
            }
            catch (Exception ex)
            {
                _active = false;
                if (wroteAny && key is not null && _snapshot is { } snapshot)
                {
                    try { snapshot.Restore(key); NotifySettingsChanged(); } catch { }
                }
                Diag.Exception("SystemProxy.Enable", ex);
            }
            finally
            {
                key?.Dispose();
            }
        }
    }

    /// <summary>
    /// Restores the saved snapshot if one exists; otherwise forces Windows ProxyEnable = 0
    /// so the user can recover immediately from a stuck proxy state.
    /// </summary>
    public static (bool Ok, string Error) ForceReset()
    {
        if (!IsSupported)
            return (false, "System proxy reset is only available on Windows.");

        lock (Gate)
        {
            _active = false;
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(InternetSettingsKeyPath, true);
                if (key is null)
                    return (false, "Unable to open Windows Internet Settings registry key.");

                var snapshot = _snapshot ?? LoadPersistedSnapshot();
                if (snapshot is not null)
                {
                    snapshot.Restore(key);
                    _snapshot = null;
                    DeletePersistedSnapshot();
                    Diag.Log("SystemProxy: force-reset restored saved snapshot");
                }
                else
                {
                    key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                    Diag.Log("SystemProxy: force-reset disabled ProxyEnable");
                }
                NotifySettingsChanged();
                return (true, "");
            }
            catch (Exception ex)
            {
                Diag.Exception("SystemProxy.ForceReset", ex);
                return (false, ex.Message);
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
            var snapshot = _snapshot ?? LoadPersistedSnapshot();
            if (snapshot is null)
                return;

            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKeyPath, true);
                if (key is null)
                    return;

                snapshot.Restore(key);
                _snapshot = null;
                DeletePersistedSnapshot();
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

    private static Listener? FindHttpListener(ConfigFile config)
    {
        foreach (var server in config.Servers)
        {
            if (!string.Equals(server.Protocol, Protocols.Http, StringComparison.OrdinalIgnoreCase))
                continue;
            if (server.Http.EnableTls || server.Http.EnableBasicAuth)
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

        var firstColon = address.IndexOf(':');
        var lastColon = address.LastIndexOf(':');
        if (lastColon <= 0 || firstColon != lastColon)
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
