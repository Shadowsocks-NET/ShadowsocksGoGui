using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ShadowsocksGoGui.Services;
using Xunit;
using ZstdSharp;

namespace ShadowsocksGoGui.Tests;

public class AppUpdateServiceTests
{
    [Theory]
    [InlineData("https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/tag/v1.5.1", "v1.5.1")]
    [InlineData("https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/tag/v1.5.1/", "v1.5.1")]
    [InlineData("https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/tag/v2.0.0-beta.1?foo=bar", "v2.0.0-beta.1")]
    [InlineData("https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases", null)]
    [InlineData("https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/tag/", null)]
    [InlineData("not a url", null)]
    [InlineData(null, null)]
    public void ParseTagFromReleasePageUrl_ExtractsTag(string? url, string? expected)
    {
        Assert.Equal(expected, AppUpdateService.ParseTagFromReleasePageUrl(url));
    }

    [Fact]
    public void SelectWindowsAsset_DoesNotFallbackFromX64ToArm64()
    {
        var assets = new List<(string Name, string Url, string? Digest, long Size)>
        {
            ("ShadowsocksGoGui-v1.6.7-windows-arm64-portable.tar.zst", "https://github.com/x/y/arm64-portable.tar.zst", null, 100),
        };
        var release = new AppUpdateRelease();

        AppUpdateService.SelectWindowsAsset(release, assets, Architecture.X64);

        Assert.Null(release.AssetName);
        Assert.Null(release.AssetUrl);
    }

    [Fact]
    public void SelectWindowsAsset_AllowsArm64ToFallbackToX64()
    {
        var assets = new List<(string Name, string Url, string? Digest, long Size)>
        {
            ("ShadowsocksGoGui-v1.6.7-windows-x64-portable.tar.zst", "https://github.com/x/y/x64-portable.tar.zst", null, 100),
        };
        var release = new AppUpdateRelease();

        AppUpdateService.SelectWindowsAsset(release, assets, Architecture.Arm64);

        Assert.Equal("ShadowsocksGoGui-v1.6.7-windows-x64-portable.tar.zst", release.AssetName);
    }

    [Fact]
    public void SelectWindowsAsset_IgnoresLegacySingleFileAssetName()
    {
        var assets = new List<(string Name, string Url, string? Digest, long Size)>
        {
            ("ShadowsocksGoGui-v1.6.5-windows-x64.tar.zst", "https://github.com/x/y/x64.tar.zst", null, 100),
        };
        var release = new AppUpdateRelease();

        AppUpdateService.SelectWindowsAsset(release, assets, Architecture.X64);

        Assert.Null(release.AssetName);
        Assert.Null(release.AssetUrl);
    }

    [Fact]
    public void ParseVersion_HandlesOversizedSegmentsWithoutThrowing()
    {
        Assert.Null(AppUpdateService.ParseVersion("v99999999999999999999.1.0"));
    }

    [Theory]
    [InlineData("v1.7.0-rc.1", "1.6.7", true)]
    [InlineData("v1.7.0-rc.3", "1.7.0-rc.2", true)]
    [InlineData("v1.7.0-rc.10", "1.7.0-rc.2", true)]
    [InlineData("v1.7.0-rc.2", "1.7.0-rc.10", false)]
    [InlineData("v1.7.0", "1.7.0-rc.3", true)]
    [InlineData("v1.7.0-rc.3", "1.7.0", false)]
    [InlineData("v1.7.0-beta.1", "1.7.0-alpha.9", true)]
    [InlineData("v1.7.0-rc.1", "1.7.0-beta.5", true)]
    [InlineData("v1.7.0-rc.3+abcdef", "1.7.0-rc.3", false)]
    [InlineData("v1.7.0-rc.3", "1.7.0-rc.3+abcdef", false)]
    public void IsNewer_ComparesSemVerPrereleasesCorrectly(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, AppUpdateService.IsNewer(candidate, current));
    }

    [Fact]
    public void ParseLatestFromReleasesListJson_RespectsChannelAndSkipsDrafts()
    {
        const string json = """
            [
              { "tag_name": "v2.0.0-alpha.1", "draft": true, "prerelease": true, "assets": [] },
              { "tag_name": "v1.7.0-rc.3", "draft": false, "prerelease": true, "assets": [] },
              { "tag_name": "v1.7.0-rc.2", "draft": false, "prerelease": true, "assets": [] },
              { "tag_name": "v1.6.7", "draft": false, "prerelease": false, "assets": [] }
            ]
            """;

        var stable = AppUpdateService.ParseLatestFromReleasesListJson(json, includePrerelease: false);
        Assert.NotNull(stable);
        Assert.Equal("v1.6.7", stable.TagName);
        Assert.False(stable.IsPrerelease);

        var beta = AppUpdateService.ParseLatestFromReleasesListJson(json, includePrerelease: true);
        Assert.NotNull(beta);
        Assert.Equal("v1.7.0-rc.3", beta.TagName);
        Assert.True(beta.IsPrerelease);
    }

    [Fact]
    public void ParseLatestFromReleasesListJson_PrefersStableOverOlderRcOfSameVersion()
    {
        const string json = """
            [
              { "tag_name": "v1.7.0-rc.3", "draft": false, "prerelease": true, "assets": [] },
              { "tag_name": "v1.7.0", "draft": false, "prerelease": false, "assets": [] }
            ]
            """;

        var beta = AppUpdateService.ParseLatestFromReleasesListJson(json, includePrerelease: true);
        Assert.NotNull(beta);
        Assert.Equal("v1.7.0", beta.TagName);
        Assert.False(beta.IsPrerelease);
    }

    [Fact]
    public void ParseTagsFromAtom_ExtractsAndDeduplicatesTags()
    {
        const string atom = """
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry><link href="https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/tag/v1.7.0-rc.3"/></entry>
              <entry><link href="https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/tag/v1.7.0-rc.3"/></entry>
              <entry><link href="https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/tag/v1.7.0-rc.2"/></entry>
              <entry><link href="https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/tag/v1.6.7"/></entry>
            </feed>
            """;

        var tags = AppUpdateService.ParseTagsFromAtom(atom);
        Assert.Equal(["v1.7.0-rc.3", "v1.7.0-rc.2", "v1.6.7"], tags);
    }

    [Fact]
    public void AppSettings_RoundTripsUpdateChannelAndNormalizesInvalidValues()
    {
        var settings = new AppSettings { UpdateChannel = "beta" };
        var json = System.Text.Json.JsonSerializer.Serialize(settings, AppJsonContext.Indented.AppSettings);
        var loaded = System.Text.Json.JsonSerializer.Deserialize(json, AppJsonContext.Indented.AppSettings);

        Assert.NotNull(loaded);
        Assert.Equal("beta", loaded.UpdateChannel);

        loaded.UpdateChannel = "nightly";
        Assert.Equal("stable", loaded.UpdateChannel);
    }

    [Theory]
    [InlineData("ShadowsocksGoGui.exe", true, "ShadowsocksGoGui.exe")]
    [InlineData("./libSkiaSharp.dll", true, "libSkiaSharp.dll")]
    [InlineData(".\\av_libglesv2.dll", true, "av_libglesv2.dll")]
    [InlineData("../evil.dll", false, "")]
    [InlineData("sub/libSkiaSharp.dll", false, "")]
    [InlineData("C:evil.dll", false, "")]
    [InlineData("CON.dll", false, "")]
    [InlineData("ShadowsocksGoGui.old", false, "")]
    [InlineData("ShadowsocksGoGui.new", false, "")]
    [InlineData("ShadowsocksGoGui.exe.old", false, "")]
    [InlineData("libSkiaSharp.dll.new", false, "")]
    [InlineData("", false, "")]
    public void TryNormalizeFlatPackageFileName_ValidatesEntries(string input, bool expectedOk, string expectedName)
    {
        var ok = AppUpdateService.TryNormalizeFlatPackageFileName(input, out var name);

        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedName, name);
    }

    [Fact]
    public async Task ExtractPackageAsync_ExtractsExeAndCompanionNativeDlls()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var archivePath = Path.Combine(tempRoot, "app.tar.zst");
            CreateTarZst(archivePath,
            [
                ("ShadowsocksGoGui.exe", "new-exe-bytes"),
                ("./av_libglesv2.dll", "new-gles-bytes"),
                ("libHarfBuzzSharp.dll", "new-hb-bytes"),
                ("libSkiaSharp.dll", "new-skia-bytes"),
            ]);

            var stagingDir = Path.Combine(tempRoot, "staging");
            Directory.CreateDirectory(stagingDir);

            var stagedExe = await AppUpdateService.ExtractPackageAsync(archivePath, stagingDir, CancellationToken.None);

            Assert.NotNull(stagedExe);
            var payloadDir = Path.GetDirectoryName(stagedExe)!;
            Assert.Equal(Path.Combine(stagingDir, "payload", "ShadowsocksGoGui.exe"), stagedExe);
            Assert.Equal("new-exe-bytes", File.ReadAllText(Path.Combine(payloadDir, "ShadowsocksGoGui.exe")));
            Assert.Equal("new-gles-bytes", File.ReadAllText(Path.Combine(payloadDir, "av_libglesv2.dll")));
            Assert.Equal("new-hb-bytes", File.ReadAllText(Path.Combine(payloadDir, "libHarfBuzzSharp.dll")));
            Assert.Equal("new-skia-bytes", File.ReadAllText(Path.Combine(payloadDir, "libSkiaSharp.dll")));
            Assert.False(File.Exists(Path.Combine(stagingDir, "app.tar")));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public async Task ExtractPackageAsync_ReturnsNullWhenExeMissing()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var archivePath = Path.Combine(tempRoot, "app.tar.zst");
            CreateTarZst(archivePath, [("libSkiaSharp.dll", "dll-only")]);

            var stagingDir = Path.Combine(tempRoot, "staging");
            Directory.CreateDirectory(stagingDir);

            var stagedExe = await AppUpdateService.ExtractPackageAsync(archivePath, stagingDir, CancellationToken.None);

            Assert.Null(stagedExe);
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Theory]
    [InlineData("../escape.dll")]
    [InlineData("nested/libSkiaSharp.dll")]
    [InlineData("ShadowsocksGoGui.exe.old")]
    public async Task ExtractPackageAsync_RejectsUnsafeArchiveEntries(string badName)
    {
        var tempRoot = CreateTempDir();
        try
        {
            var archivePath = Path.Combine(tempRoot, "app.tar.zst");
            CreateTarZst(archivePath,
            [
                ("ShadowsocksGoGui.exe", "exe"),
                (badName, "payload"),
            ]);

            var stagingDir = Path.Combine(tempRoot, "staging");
            Directory.CreateDirectory(stagingDir);

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                AppUpdateService.ExtractPackageAsync(archivePath, stagingDir, CancellationToken.None));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public async Task ExtractPackageAsync_RejectsSymlinkEntries()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var archivePath = Path.Combine(tempRoot, "app.tar.zst");
            using (var file = File.Create(archivePath))
            using (var zstd = new CompressionStream(file))
            using (var writer = new TarWriter(zstd, TarEntryFormat.Pax, leaveOpen: true))
            {
                var link = new PaxTarEntry(TarEntryType.SymbolicLink, "libSkiaSharp.dll")
                {
                    LinkName = "../outside.dll",
                };
                writer.WriteEntry(link);
            }

            var stagingDir = Path.Combine(tempRoot, "staging");
            Directory.CreateDirectory(stagingDir);

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                AppUpdateService.ExtractPackageAsync(archivePath, stagingDir, CancellationToken.None));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public void TryDeleteOldBackupsInDirectory_RemovesBackupDirAndLegacyBackupOnly()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var exe = Path.Combine(tempRoot, "ShadowsocksGoGui.exe");
            var dll = Path.Combine(tempRoot, "libSkiaSharp.dll");
            var legacyBackup = Path.Combine(tempRoot, "ShadowsocksGoGui.exe.old");
            var backupDir = Path.Combine(tempRoot, "ShadowsocksGoGui.old");
            Directory.CreateDirectory(backupDir);
            File.WriteAllText(exe, "exe");
            File.WriteAllText(dll, "dll");
            File.WriteAllText(legacyBackup, "legacy");
            File.WriteAllText(Path.Combine(backupDir, "ShadowsocksGoGui.exe"), "old-exe");
            File.WriteAllText(Path.Combine(backupDir, "libSkiaSharp.dll"), "old-dll");

            var ok = AppUpdateService.TryDeleteOldBackupsInDirectory(tempRoot, out var error);

            Assert.True(ok, error);
            Assert.True(File.Exists(exe));
            Assert.True(File.Exists(dll));
            Assert.False(File.Exists(legacyBackup));
            Assert.False(Directory.Exists(backupDir));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public void BoundedReadStream_RejectsReadsExceedingLimit()
    {
        using var inner = new MemoryStream(new byte[32]);
        using var bounded = new BoundedReadStream(inner, maxBytes: 16);
        var buf = new byte[10];

        Assert.Equal(10, bounded.Read(buf, 0, buf.Length));
        Assert.Throws<InvalidDataException>(() => bounded.Read(buf, 0, buf.Length));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpdaterScript_ReplacesPortableFilesBacksUpOldAndPreservesUserFiles(bool preStagedInSwapDir)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var tempRoot = CreateTempDir();
        try
        {
            // Brackets in the folder name verify every script operation uses -LiteralPath / .NET APIs.
            var appDir = Path.Combine(tempRoot, "app[portable]");
            var stagingDir = Path.Combine(tempRoot, "staging");
            var payloadDir = preStagedInSwapDir
                ? Path.Combine(appDir, "ShadowsocksGoGui.new")
                : Path.Combine(stagingDir, "payload");
            Directory.CreateDirectory(appDir);
            Directory.CreateDirectory(stagingDir);
            Directory.CreateDirectory(payloadDir);

            File.WriteAllText(Path.Combine(appDir, "ShadowsocksGoGui.exe"), "v1-exe");
            File.WriteAllText(Path.Combine(appDir, "av_libglesv2.dll"), "v1-gles");
            File.WriteAllText(Path.Combine(appDir, "libHarfBuzzSharp.dll"), "v1-hb");
            File.WriteAllText(Path.Combine(appDir, "libSkiaSharp.dll"), "v1-skia");
            File.WriteAllText(Path.Combine(appDir, "shadowsocks-go.exe"), "user-core");

            File.WriteAllText(Path.Combine(payloadDir, "ShadowsocksGoGui.exe"), "v2-exe");
            File.WriteAllText(Path.Combine(payloadDir, "av_libglesv2.dll"), "v2-gles");
            File.WriteAllText(Path.Combine(payloadDir, "libHarfBuzzSharp.dll"), "v2-hb");
            File.WriteAllText(Path.Combine(payloadDir, "libSkiaSharp.dll"), "v2-skia");

            var scriptPath = Path.Combine(stagingDir, "apply-update.ps1");
            File.WriteAllText(scriptPath, AppUpdateService.UpdaterScript, new UTF8Encoding(false));

            var powershell = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            var psi = new ProcessStartInfo(File.Exists(powershell) ? powershell : "powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(scriptPath);
            psi.ArgumentList.Add("-ParentPid");
            psi.ArgumentList.Add("0");
            psi.ArgumentList.Add("-Target");
            psi.ArgumentList.Add(Path.Combine(appDir, "ShadowsocksGoGui.exe"));
            psi.ArgumentList.Add("-PayloadDir");
            psi.ArgumentList.Add(payloadDir);
            psi.ArgumentList.Add("-StagingDir");
            psi.ArgumentList.Add(stagingDir);
            psi.ArgumentList.Add("-SkipLaunch");

            using var proc = Process.Start(psi)!;
            Assert.True(proc.WaitForExit(15_000), "Updater script did not exit in time.");
            var stderr = proc.StandardError.ReadToEnd();
            Assert.True(proc.ExitCode == 0, $"Updater script failed ({proc.ExitCode}): {stderr}");

            Assert.Equal("v2-exe", File.ReadAllText(Path.Combine(appDir, "ShadowsocksGoGui.exe")));
            Assert.Equal("v2-gles", File.ReadAllText(Path.Combine(appDir, "av_libglesv2.dll")));
            Assert.Equal("v2-hb", File.ReadAllText(Path.Combine(appDir, "libHarfBuzzSharp.dll")));
            Assert.Equal("v2-skia", File.ReadAllText(Path.Combine(appDir, "libSkiaSharp.dll")));
            Assert.Equal("user-core", File.ReadAllText(Path.Combine(appDir, "shadowsocks-go.exe")));

            var backupDir = Path.Combine(appDir, "ShadowsocksGoGui.old");
            Assert.True(Directory.Exists(backupDir));
            Assert.Equal("v1-exe", File.ReadAllText(Path.Combine(backupDir, "ShadowsocksGoGui.exe")));
            Assert.Equal("v1-skia", File.ReadAllText(Path.Combine(backupDir, "libSkiaSharp.dll")));
            Assert.False(Directory.Exists(Path.Combine(appDir, "ShadowsocksGoGui.new")));
            Assert.False(Directory.Exists(stagingDir));

            Assert.True(AppUpdateService.TryDeleteOldBackupsInDirectory(appDir, out var cleanupError), cleanupError);
            Assert.False(Directory.Exists(backupDir));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    private static void CreateTarZst(string path, (string Name, string Content)[] entries)
    {
        using var file = File.Create(path);
        using var zstd = new CompressionStream(file);
        using var writer = new TarWriter(zstd, TarEntryFormat.Pax, leaveOpen: true);
        foreach (var (name, content) in entries)
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            var entry = new PaxTarEntry(TarEntryType.RegularFile, name)
            {
                DataStream = new MemoryStream(bytes),
            };
            writer.WriteEntry(entry);
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ssgogui-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
        }
    }
}
