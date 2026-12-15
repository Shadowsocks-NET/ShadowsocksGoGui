using System;
using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class CoreWebProxyTests
{
    [Fact]
    public void NoResolver_MeansDirectConnection()
    {
        CoreWebProxy.Resolver = null;
        var destination = new Uri("https://example.com/sub");

        Assert.True(CoreWebProxy.Instance.IsBypassed(destination));
        Assert.Equal(destination, CoreWebProxy.Instance.GetProxy(destination));
    }

    [Fact]
    public void Proxy_IsResolvedPerRequest_NotCachedAtFirstUse()
    {
        var first = new Uri("http://127.0.0.1:8080");
        var second = new Uri("http://127.0.0.1:9090");
        Uri? current = first;
        CoreWebProxy.Resolver = () => current;
        try
        {
            var destination = new Uri("https://example.com/sub");
            Assert.False(CoreWebProxy.Instance.IsBypassed(destination));
            Assert.Equal(first, CoreWebProxy.Instance.GetProxy(destination));

            // Profile switch: the listener port changed after the first request.
            current = second;
            Assert.Equal(second, CoreWebProxy.Instance.GetProxy(destination));

            // Core stopped: fall back to direct instead of a dead proxy.
            current = null;
            Assert.True(CoreWebProxy.Instance.IsBypassed(destination));
            Assert.Equal(destination, CoreWebProxy.Instance.GetProxy(destination));
        }
        finally
        {
            CoreWebProxy.Resolver = null;
        }
    }
}