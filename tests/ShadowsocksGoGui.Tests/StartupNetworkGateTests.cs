using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class StartupNetworkGateTests
{
    [Theory]
    [InlineData(true, true, true, true, true)]
    [InlineData(true, true, false, true, false)]
    [InlineData(true, true, true, false, false)]
    [InlineData(false, true, true, true, false)]
    [InlineData(true, false, false, false, true)]
    public void CanRun_RequiresCoreAndProxyWhenSystemProxyIsSupported(
        bool coreRunning, bool proxySupported, bool syncSystemProxy, bool proxyActive, bool expected)
    {
        Assert.Equal(expected, StartupNetworkGate.CanRun(
            coreRunning, proxySupported, syncSystemProxy, proxyActive));
    }
}
