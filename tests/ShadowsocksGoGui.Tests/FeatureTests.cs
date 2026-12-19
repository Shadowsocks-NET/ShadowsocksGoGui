using System;
using System.Diagnostics;
using System.Threading.Tasks;
using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class FeatureTests
{
    [Fact]
    public void Watchdog_AppliesExponentialBackoffExhaustsAndResetsAfterWindow()
    {
        var watchdog = new CoreCrashWatchdog();
        var t = new DateTime(2026, 8, 4, 12, 0, 0, DateTimeKind.Utc);

        var d1 = watchdog.RecordCrash(t);
        var d2 = watchdog.RecordCrash(t.AddSeconds(5));
        var d3 = watchdog.RecordCrash(t.AddSeconds(10));
        var d4 = watchdog.RecordCrash(t.AddSeconds(20));
        var d5 = watchdog.RecordCrash(t.AddSeconds(35));
        var d6 = watchdog.RecordCrash(t.AddSeconds(40));

        Assert.True(d1.ShouldRestart);
        Assert.Equal(TimeSpan.FromSeconds(1), d1.Delay);
        Assert.Equal(1, d1.Attempt);

        Assert.True(d2.ShouldRestart);
        Assert.Equal(TimeSpan.FromSeconds(2), d2.Delay);

        Assert.True(d3.ShouldRestart);
        Assert.Equal(TimeSpan.FromSeconds(5), d3.Delay);

        Assert.True(d4.ShouldRestart);
        Assert.Equal(TimeSpan.FromSeconds(10), d4.Delay);

        Assert.True(d5.ShouldRestart);
        Assert.Equal(TimeSpan.FromSeconds(30), d5.Delay);

        Assert.False(d6.ShouldRestart);
        Assert.Equal(watchdog.MaxAttempts, d6.Attempt);

        // After staying quiet longer than ResetWindow, attempts reset to 1.
        var afterWindow = watchdog.RecordCrash(t.AddSeconds(40) + CoreCrashWatchdog.ResetWindow + TimeSpan.FromSeconds(1));
        Assert.True(afterWindow.ShouldRestart);
        Assert.Equal(1, afterWindow.Attempt);
        Assert.Equal(TimeSpan.FromSeconds(1), afterWindow.Delay);
    }

    [Fact]
    public async Task CoreService_UnexpectedExit_FiresOnCrashAfterStartup_NotOnStop()
    {
        var unexpectedCount = 0;
        int? lastCode = null;
        var exitedTcs = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var core = new CoreService(_ => { });
        core.UnexpectedExit += (_, code) =>
        {
            Interlocked.Increment(ref unexpectedCount);
            lastCode = code;
            exitedTcs.TrySetResult(code);
        };

        // Start a process that stays alive past the startup probe, then exits with code 9.
        var result = await core.StartProcessAsync(CreateDelayedExitStartInfo(500, 9), null, TimeSpan.FromMilliseconds(100));
        Assert.True(result.Success, result.Message);

        var completed = await Task.WhenAny(exitedTcs.Task, Task.Delay(5000));
        Assert.Same(exitedTcs.Task, completed);
        Assert.Equal(1, unexpectedCount);
        Assert.Equal(9, lastCode);

        // Intentional stop must NOT raise UnexpectedExit.
        var second = await core.StartProcessAsync(CreateDelayedExitStartInfo(10_000, 0), null, TimeSpan.FromMilliseconds(100));
        Assert.True(second.Success, second.Message);
        await core.StopAsync();
        await Task.Delay(150);
        Assert.Equal(1, unexpectedCount);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    [InlineData("localhost; 127.*; 10.* , 192.168.*\n<local>;LOCALHOST", "localhost;127.*;10.*;192.168.*;<local>")]
    public void SystemProxyService_NormalizeBypassList_NormalizesAndDeduplicates(string? input, string expected)
    {
        Assert.Equal(expected, SystemProxyService.NormalizeBypassList(input));
    }

    [Theory]
    [InlineData("12:00:00 2026-08-04T12:00:00+0800\tERROR\tfailed to dial", CoreLogSeverity.Error)]
    [InlineData("12:00:00 {\"level\":\"fatal\",\"msg\":\"boom\"}", CoreLogSeverity.Error)]
    [InlineData("12:00:00 2026-08-04T12:00:00+0800\tWARN\tslow response", CoreLogSeverity.Warn)]
    [InlineData("12:00:00 [core] process exited (code 2)", CoreLogSeverity.Error)]
    [InlineData("12:00:00 [core] process exited (code 0)", CoreLogSeverity.Gui)]
    [InlineData("12:00:00 [gui] started shadowsocks-go (pid 123)", CoreLogSeverity.Gui)]
    [InlineData("12:00:00 2026-08-04T12:00:00+0800\tINFO\tlistening on 127.0.0.1:1080", CoreLogSeverity.Info)]
    public void CoreLogFilter_ClassifiesSeverityAccurately(string line, CoreLogSeverity expected)
    {
        Assert.Equal(expected, CoreLogFilter.Classify(line));
    }

    [Fact]
    public void CoreLogFilter_FiltersBySeverityAndQuery()
    {
        var err = new CoreLogEntry("12:00:00 \tERROR\tdns timeout", CoreLogSeverity.Error);
        var warn = new CoreLogEntry("12:00:01 \tWARN\tretrying dns", CoreLogSeverity.Warn);
        var info = new CoreLogEntry("12:00:02 \tINFO\tdns ok", CoreLogSeverity.Info);

        Assert.True(CoreLogFilter.Matches(err, CoreLogFilterMode.ErrorOnly, "DNS"));
        Assert.False(CoreLogFilter.Matches(warn, CoreLogFilterMode.ErrorOnly, "dns"));
        Assert.True(CoreLogFilter.Matches(warn, CoreLogFilterMode.WarnAndError, "dns"));
        Assert.False(CoreLogFilter.Matches(info, CoreLogFilterMode.WarnAndError, "dns"));
        Assert.True(CoreLogFilter.Matches(info, CoreLogFilterMode.All, "ok"));
        Assert.False(CoreLogFilter.Matches(info, CoreLogFilterMode.All, "timeout"));
    }

    private static ProcessStartInfo CreateDelayedExitStartInfo(int delayMs, int exitCode)
    {
        if (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo("powershell.exe")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add($"Start-Sleep -Milliseconds {delayMs}; exit {exitCode}");
            return psi;
        }

        var seconds = Math.Max(1, (int)Math.Ceiling(delayMs / 1000.0));
        var unixPsi = new ProcessStartInfo("/bin/sh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        unixPsi.ArgumentList.Add("-c");
        unixPsi.ArgumentList.Add($"sleep {seconds}; exit {exitCode}");
        return unixPsi;
    }
}
