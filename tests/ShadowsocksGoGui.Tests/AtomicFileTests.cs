using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class AtomicFileTests
{
    [Fact]
    public async Task ConcurrentWrites_DoNotFailOrLeaveTemporaryFiles()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "profile.json");
        var payload = new string('x', 64 * 1024);

        var writes = Enumerable.Range(0, 32)
            .Select(i => Task.Run(() => AtomicFile.WriteAllText(path, payload + i)))
            .ToArray();

        await Task.WhenAll(writes);

        Assert.True(File.Exists(path));
        Assert.True(File.Exists(path + ".bak"));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
        Assert.StartsWith(payload, File.ReadAllText(path));
    }

    [Fact]
    public void Delete_RemovesTheFileItsBackupAndLeftoverTemps()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "profile.json");
        var staleTemp = path + ".crashed.tmp";

        AtomicFile.WriteAllText(path, "first");
        AtomicFile.WriteAllText(path, "second");
        File.WriteAllText(staleTemp, "left over");

        AtomicFile.Delete(path);

        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".bak"));
        Assert.False(File.Exists(staleTemp));
    }

    [Fact]
    public void DeleteBackup_KeepsTheCurrentFile()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "settings.json");

        AtomicFile.WriteAllText(path, "first");
        AtomicFile.WriteAllText(path, "second");

        AtomicFile.DeleteBackup(path);

        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".bak"));
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("ssgo-tests-").FullName;

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }
}
