using System;

namespace ShadowsocksGoGui.Services;

/// <summary>
/// Decides whether startup update/subscription requests are safe to send. On Windows
/// they must follow an active system proxy; platforms without system-proxy integration
/// keep the previous core-running behavior.
/// </summary>
public static class StartupNetworkGate
{
    public static bool CanRun(bool coreRunning, bool proxySupported, bool syncSystemProxy, bool proxyActive)
    {
        if (!coreRunning)
            return false;
        if (!proxySupported)
            return true;
        return syncSystemProxy && proxyActive;
    }
}
