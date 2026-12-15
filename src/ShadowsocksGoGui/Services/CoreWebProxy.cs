using System;
using System.Collections.Generic;
using System.Net;

namespace ShadowsocksGoGui.Services;

/// <summary>
/// Explicit proxy for outbound GUI requests (core updates, subscriptions, rule sets).
/// Per Microsoft's guidance, proxy settings must be configured before an HttpClient's
/// first request: HttpClient.DefaultProxy caches the WinINET state at first use and
/// later system-proxy changes may not be reflected. Handlers therefore receive this
/// instance at construction, and the current core listener is resolved per request.
///
/// Resolution order: the running core's local HTTP listener, then the Windows per-user
/// system proxy (a corporate proxy or another local proxy client the user relies on),
/// then a direct connection.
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

    /// <summary>
    /// Fallback consulted when the core has no usable HTTP listener: the system proxy for
    /// the destination, or null. Injectable so tests do not depend on the machine's
    /// registry. Before v1.5.2 the fallback was missing and GUI requests went direct,
    /// ignoring a system proxy that browsers still used, so update checks failed on
    /// networks where GitHub is only reachable through that proxy.
    /// </summary>
    public static Func<Uri, Uri?>? SystemProxyResolver { get; set; } = SystemProxyService.ResolveSystemProxyUri;

    public static Uri? Current => Resolver?.Invoke();

    public ICredentials? Credentials { get; set; }

    /// <summary>
    /// Ordered, de-duplicated routes to try for a destination: core proxy, system proxy,
    /// then direct (<see cref="ProxyRoute.ProxyUri"/> is null). Callers that can retry on
    /// a transport failure use this list; single-shot callers rely on <see cref="GetProxy"/>.
    /// </summary>
    public static IReadOnlyList<ProxyRoute> GetRoutes(Uri destination)
    {
        var routes = new List<ProxyRoute>(3);
        var core = Current;
        if (core is not null)
            routes.Add(new ProxyRoute("core", core));

        var system = SystemProxyResolver?.Invoke(destination);
        if (system is not null && system != core)
            routes.Add(new ProxyRoute("system", system));

        routes.Add(new ProxyRoute("direct", null));
        return routes;
    }

    private static Uri? Resolve(Uri destination) => Current ?? SystemProxyResolver?.Invoke(destination);

    public Uri? GetProxy(Uri destination) => Resolve(destination) ?? destination;

    public bool IsBypassed(Uri host) => Resolve(host) is null;
}

/// <summary>One proxy route: <see cref="ProxyUri"/> is null for a direct connection.</summary>
public readonly record struct ProxyRoute(string Name, Uri? ProxyUri);