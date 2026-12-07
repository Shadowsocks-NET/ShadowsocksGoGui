using System;
using System.Net;

namespace ShadowsocksGoGui.Services;

/// <summary>
/// Explicit proxy for outbound GUI requests (core updates, subscriptions, rule sets).
/// Per Microsoft's guidance, proxy settings must be configured before an HttpClient's
/// first request: HttpClient.DefaultProxy caches the WinINET state at first use and
/// later system-proxy changes may not be reflected. Handlers therefore receive this
/// instance at construction, and the current core listener is resolved per request.
/// </summary>
public sealed class CoreWebProxy : IWebProxy
{
    public static CoreWebProxy Instance { get; } = new();

    /// <summary>
    /// Wired once by the UI host: returns the current local HTTP proxy endpoint, or null
    /// when the core is stopped or the profile has no usable HTTP listener. SOCKS5-only
    /// profiles yield null because .NET proxies only support HTTP CONNECT.
    /// </summary>
    public static Func<Uri?>? Resolver { get; set; }

    public static Uri? Current => Resolver?.Invoke();

    public ICredentials? Credentials { get; set; }

    public Uri? GetProxy(Uri destination) => Current ?? destination;

    public bool IsBypassed(Uri host) => Current is null;
}