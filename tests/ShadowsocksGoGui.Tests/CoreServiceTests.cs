using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class CoreServiceTests
{
    [Fact]
    public void ParseLatestRelease_ExtractsAssetDigestAndSize()
    {
        var suffix = CoreService.PlatformAssetSuffix();
        var assetName = "shadowsocks-go-v1.15.0-" + suffix;
        var expectedDigest = "sha256:" + new string('a', 64);
        var json = $$"""
            {
              "tag_name": "v1.15.0",
              "html_url": "https://github.com/database64128/shadowsocks-go/releases/tag/v1.15.0",
              "published_at": "2026-01-01T00:00:00Z",
              "assets": [
                {
                  "name": "{{assetName}}",
                  "browser_download_url": "https://example.invalid/{{assetName}}",
                  "digest": "{{expectedDigest}}",
                  "size": 12345
                }
              ]
            }
            """;

        var release = CoreService.ParseLatestRelease(json, "v1.14.0");

        Assert.True(release.HasUpdate);
        Assert.Equal(assetName, release.AssetName);
        Assert.Equal(expectedDigest, release.AssetDigest);
        Assert.Equal(12345, release.AssetSize);
    }

    [Fact]
    public async Task VerifyArchiveAsync_AcceptsMatchingSha256Digest()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "core.tar.zst");
        var bytes = Encoding.UTF8.GetBytes("verified-core-archive");
        await File.WriteAllBytesAsync(path, bytes);
        var hex = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        var release = new CoreRelease
        {
            AssetSize = bytes.Length,
            AssetDigest = "sha256:" + hex.ToUpperInvariant(),
        };

        var (ok, error) = await CoreService.VerifyArchiveAsync(release, path);

        Assert.True(ok, error);
        Assert.Equal("", error);
    }

    [Fact]
    public async Task VerifyArchiveAsync_RejectsMissingDigest()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "core.tar.zst");
        await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3, 4 });

        var release = new CoreRelease { AssetSize = 4, AssetDigest = null };

        var (ok, error) = await CoreService.VerifyArchiveAsync(release, path);

        Assert.False(ok);
        Assert.Contains("missing", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifyArchiveAsync_RejectsMismatchedDigest()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "core.tar.zst");
        await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3, 4 });

        var release = new CoreRelease
        {
            AssetSize = 4,
            AssetDigest = "sha256:" + new string('0', 64),
        };

        var (ok, error) = await CoreService.VerifyArchiveAsync(release, path);

        Assert.False(ok);
        Assert.Contains("SHA-256", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifyArchiveAsync_RejectsSizeMismatch()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "core.tar.zst");
        var bytes = new byte[] { 1, 2, 3, 4 };
        await File.WriteAllBytesAsync(path, bytes);
        var hex = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        var release = new CoreRelease { AssetSize = 100, AssetDigest = "sha256:" + hex };

        var (ok, error) = await CoreService.VerifyArchiveAsync(release, path);

        Assert.False(ok);
        Assert.Contains("size mismatch", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CopyAsync_RejectsStreamExceedingLimit()
    {
        await using var source = new MemoryStream(new byte[256]);
        await using var target = new MemoryStream();

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            AtomicFile.CopyAsync(source, target, maxBytes: 128, totalBytes: 256, progress: null));
    }

    [Fact]
    public async Task ProcessLifecycle_KeepSystemProxyDoesNotDisableNewRunOnLateExit()
    {
        var proxyEvents = new List<string?>();
        var core = new CoreService(ep =>
        {
            lock (proxyEvents)
                proxyEvents.Add(ep?.Value);
        });

        var endpointA = new SystemProxyService.ProxyEndpoint("127.0.0.1:8080", "HTTP a");
        var endpointB = new SystemProxyService.ProxyEndpoint("127.0.0.1:8081", "HTTP b");

        try
        {
            var first = await core.StartProcessAsync(CreateSleepStartInfo(), endpointA, TimeSpan.FromMilliseconds(150));
            Assert.True(first.Success, first.Message);
            Assert.True(core.IsRunning);

            await core.StopAsync(keepSystemProxy: true);
            Assert.False(core.IsRunning);

            var second = await core.StartProcessAsync(CreateSleepStartInfo(), endpointB, TimeSpan.FromMilliseconds(150));
            Assert.True(second.Success, second.Message);
            Assert.True(core.IsRunning);

            // Give any late Process.Exited callback from the first process time to run.
            await Task.Delay(250);

            Assert.True(core.IsRunning);
            lock (proxyEvents)
            {
                Assert.Equal(new[] { "127.0.0.1:8080", "127.0.0.1:8081" }, proxyEvents);
            }
        }
        finally
        {
            await core.StopAsync();
        }
    }

    [Fact]
    public async Task ProcessLifecycle_ConcurrentStartIsRejectedWhileRunning()
    {
        var core = new CoreService(_ => { });
        try
        {
            var start1 = core.StartProcessAsync(CreateSleepStartInfo(), null, TimeSpan.FromMilliseconds(200));
            var start2 = core.StartProcessAsync(CreateSleepStartInfo(), null, TimeSpan.FromMilliseconds(200));
            var results = await Task.WhenAll(start1, start2);

            Assert.Equal(1, results.Count(r => r.Success));
            Assert.Equal(1, results.Count(r => !r.Success));
            Assert.True(core.IsRunning);
        }
        finally
        {
            await core.StopAsync();
        }
    }

    [Fact]
    public async Task ProcessLifecycle_EarlyExitClearsStateAndDisablesProxy()
    {
        var proxyDisabled = 0;
        var core = new CoreService(ep =>
        {
            if (ep is null)
                Interlocked.Increment(ref proxyDisabled);
        });

        var result = await core.StartProcessAsync(
            CreateExitStartInfo(7),
            new SystemProxyService.ProxyEndpoint("127.0.0.1:8080", "HTTP a"),
            TimeSpan.FromMilliseconds(250));

        Assert.False(result.Success);
        Assert.False(core.IsRunning);
        Assert.Null(core.ProcessId);
        Assert.True(proxyDisabled >= 1);
    }

    [Fact]
    public async Task ProcessLifecycle_ImmediateCrashReturnsPromptlyWithoutWaitingFullProbeDelay()
    {
        using var core = new CoreService(_ => { });
        var sw = Stopwatch.StartNew();

        var result = await core.StartProcessAsync(
            CreateExitStartInfo(3),
            null,
            TimeSpan.FromSeconds(5));
        sw.Stop();

        Assert.False(result.Success);
        Assert.False(core.IsRunning);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Expected prompt exit detection, took {sw.Elapsed}");
    }

    [Fact]
    public async Task CopyAndHashSha256Async_ComputesExactDigestAndEnforcesLimit()
    {
        var payload = Encoding.UTF8.GetBytes("single-pass-streaming-sha256-verification");
        var expectedHex = Convert.ToHexStringLower(SHA256.HashData(payload));

        await using var source = new MemoryStream(payload);
        await using var target = new MemoryStream();
        var (copied, actualHex) = await AtomicFile.CopyAndHashSha256Async(source, target, maxBytes: 1024, totalBytes: payload.Length, progress: null);

        Assert.Equal(payload.Length, copied);
        Assert.Equal(expectedHex, actualHex);
        Assert.Equal(payload, target.ToArray());

        await using var overSource = new MemoryStream(new byte[64]);
        await using var overTarget = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            AtomicFile.CopyAndHashSha256Async(overSource, overTarget, maxBytes: 32, totalBytes: 64, progress: null));
    }

    private static ProcessStartInfo CreateSleepStartInfo()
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
            psi.ArgumentList.Add("Start-Sleep -Seconds 15");
            return psi;
        }

        var unixPsi = new ProcessStartInfo("sleep")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        unixPsi.ArgumentList.Add("15");
        return unixPsi;
    }

    private static ProcessStartInfo CreateExitStartInfo(int exitCode)
    {
        if (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo("cmd.exe")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add($"exit {exitCode}");
            return psi;
        }

        var unixPsi = new ProcessStartInfo("/bin/sh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        unixPsi.ArgumentList.Add("-c");
        unixPsi.ArgumentList.Add($"exit {exitCode}");
        return unixPsi;
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("ssgo-core-tests-").FullName;

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }
}
