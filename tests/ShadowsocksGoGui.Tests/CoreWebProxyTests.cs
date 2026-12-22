using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class CoreWebProxyTests
{
    private static void WithResolvers(Func<Uri?>? core, Func<Uri, Uri?>? system, Action test)
    {
        var originalCore = CoreWebProxy.Resolver;
        var originalSystem = CoreWebProxy.SystemProxyResolver;
        CoreWebProxy.Resolver = core;
        CoreWebProxy.SystemProxyResolver = system;
        try
        {
            test();
        }
        finally
        {
            CoreWebProxy.Resolver = originalCore;
            CoreWebProxy.SystemProxyResolver = originalSystem;
        }
    }

    [Fact]
    public void NoProxyConfigured_MeansDirectConnection()
    {
        WithResolvers(null, _ => null, () =>
        {
            var destination = new Uri("https://example.com/sub");

            Assert.True(CoreWebProxy.Instance.IsBypassed(destination));
            Assert.Equal(destination, CoreWebProxy.Instance.GetProxy(destination));
            var routes = CoreWebProxy.GetRoutes(destination);
            var only = Assert.Single(routes);
            Assert.Equal("direct", only.Name);
            Assert.Null(only.ProxyUri);
        });
    }

    [Fact]
    public void Proxy_IsResolvedPerRequest_NotCachedAtFirstUse()
    {
        var first = new Uri("http://127.0.0.1:8080");
        var second = new Uri("http://127.0.0.1:9090");
        Uri? current = first;
        WithResolvers(() => current, _ => null, () =>
        {
            var destination = new Uri("https://example.com/sub");
            Assert.False(CoreWebProxy.Instance.IsBypassed(destination));
            Assert.Equal(first, CoreWebProxy.Instance.GetProxy(destination));

            // Profile switch: the listener port changed after the first request.
            current = second;
            Assert.Equal(second, CoreWebProxy.Instance.GetProxy(destination));

            // Core stopped, no system proxy: fall back to direct instead of a dead proxy.
            current = null;
            Assert.True(CoreWebProxy.Instance.IsBypassed(destination));
            Assert.Equal(destination, CoreWebProxy.Instance.GetProxy(destination));
        });
    }

    [Fact]
    public void WithoutCoreListener_FallsBackToTheSystemProxy()
    {
        // Regression: v1.5.0 ignored the Windows system proxy whenever the core was not
        // running, so update checks went direct and failed where GitHub needs a proxy.
        var system = new Uri("http://192.168.10.150:8080");
        WithResolvers(null, _ => system, () =>
        {
            var destination = new Uri("https://api.github.com/repos/x/y/releases/latest");

            Assert.False(CoreWebProxy.Instance.IsBypassed(destination));
            Assert.Equal(system, CoreWebProxy.Instance.GetProxy(destination));
            var routes = CoreWebProxy.GetRoutes(destination);
            Assert.Equal(new[] { "system", "direct" }, routes.Select(r => r.Name).ToArray());
            Assert.Equal(system, routes[0].ProxyUri);
        });
    }

    [Fact]
    public void CoreListener_WinsOverSystemProxy_AndRoutesFallBackInOrder()
    {
        var core = new Uri("http://127.0.0.1:10808");
        var system = new Uri("http://192.168.10.150:8080");
        WithResolvers(() => core, _ => system, () =>
        {
            var destination = new Uri("https://api.github.com/");

            Assert.Equal(core, CoreWebProxy.Instance.GetProxy(destination));
            var routes = CoreWebProxy.GetRoutes(destination);
            Assert.Equal(new[] { "core", "system", "direct" }, routes.Select(r => r.Name).ToArray());
            Assert.Equal(core, routes[0].ProxyUri);
            Assert.Equal(system, routes[1].ProxyUri);
            Assert.Null(routes[2].ProxyUri);
        });
    }

    [Fact]
    public void Routes_SkipSystemProxyThatEqualsTheCoreProxy()
    {
        var shared = new Uri("http://127.0.0.1:10808");
        WithResolvers(() => shared, _ => shared, () =>
        {
            var routes = CoreWebProxy.GetRoutes(new Uri("https://api.github.com/"));

            Assert.Equal(new[] { "core", "direct" }, routes.Select(r => r.Name).ToArray());
        });
    }

    [Fact]
    public async Task SafeHttp_ProxyTunnel500_RetriesThenFallsBackToDirect()
    {
        var originalCore = CoreWebProxy.Resolver;
        var originalSystem = CoreWebProxy.SystemProxyResolver;
        var originalSender = SafeHttp.SendOverrideForTests;
        var attempts = new List<string>();
        try
        {
            CoreWebProxy.Resolver = () => new Uri("http://127.0.0.1:8080");
            CoreWebProxy.SystemProxyResolver = _ => null;
            SafeHttp.SendOverrideForTests = (route, _, _, _) =>
            {
                attempts.Add(route.Name);
                if (route.ProxyUri is not null)
                {
                    throw new HttpRequestException(
                        HttpRequestError.ProxyTunnelError,
                        "The proxy tunnel request to proxy 'http://127.0.0.1:8080' failed with status code '500'.");
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("ok"),
                });
            };

            var body = await SafeHttp.GetStringAsync("https://example.com/test");

            Assert.Equal("ok", body);
            Assert.Equal(new[] { "core", "core", "direct" }, attempts);
        }
        finally
        {
            CoreWebProxy.Resolver = originalCore;
            CoreWebProxy.SystemProxyResolver = originalSystem;
            SafeHttp.SendOverrideForTests = originalSender;
        }
    }

    [Fact]
    public async Task SafeHttp_Origin404_DoesNotFallbackToDirect()
    {
        var originalCore = CoreWebProxy.Resolver;
        var originalSystem = CoreWebProxy.SystemProxyResolver;
        var originalSender = SafeHttp.SendOverrideForTests;
        var attempts = new List<string>();
        try
        {
            CoreWebProxy.Resolver = () => new Uri("http://127.0.0.1:8080");
            CoreWebProxy.SystemProxyResolver = _ => null;
            SafeHttp.SendOverrideForTests = (route, _, _, _) =>
            {
                attempts.Add(route.Name);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            };

            await Assert.ThrowsAsync<HttpRequestException>(() =>
                SafeHttp.GetStringAsync("https://example.com/missing"));
            Assert.Equal(new[] { "core" }, attempts);
        }
        finally
        {
            CoreWebProxy.Resolver = originalCore;
            CoreWebProxy.SystemProxyResolver = originalSystem;
            SafeHttp.SendOverrideForTests = originalSender;
        }
    }

    [Fact]
    public async Task SafeHttp_HttpsToHttpRedirectDowngrade_AbortsWithoutRouteFallback()
    {
        var originalCore = CoreWebProxy.Resolver;
        var originalSystem = CoreWebProxy.SystemProxyResolver;
        var originalSender = SafeHttp.SendOverrideForTests;
        var attempts = new List<string>();
        try
        {
            CoreWebProxy.Resolver = () => new Uri("http://127.0.0.1:8080");
            CoreWebProxy.SystemProxyResolver = _ => null;
            SafeHttp.SendOverrideForTests = (route, _, _, _) =>
            {
                attempts.Add(route.Name);
                var resp = new HttpResponseMessage(HttpStatusCode.Found);
                resp.Headers.Location = new Uri("http://downgraded.example.com/payload");
                return Task.FromResult(resp);
            };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                SafeHttp.ResolveRedirectAsync("https://example.com/latest", static _ => false));
            Assert.Equal(new[] { "core" }, attempts);
        }
        finally
        {
            CoreWebProxy.Resolver = originalCore;
            CoreWebProxy.SystemProxyResolver = originalSystem;
            SafeHttp.SendOverrideForTests = originalSender;
        }
    }
}