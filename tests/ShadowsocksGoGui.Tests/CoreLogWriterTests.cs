using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class CoreLogWriterTests
{
    [Fact]
    public void WritesEachStreamToItsOwnDailyFile()
    {
        using var dir = new TempDirectory();
        var now = new DateTime(2026, 8, 4, 14, 2, 0);

        using (var writer = new CoreLogWriter(dir.Path, 0, () => now))
        {
            writer.Enqueue(CoreLogStream.StdOut, "[gui] started shadowsocks-go (pid 4242)");
            writer.Enqueue(CoreLogStream.StdErr, "2026-08-04T14:02:11.123+0800\terror\tsomething broke");
            writer.Flush();
        }

        var outPath = Path.Combine(dir.Path, "ssgo_20260804.out.log");
        var errPath = Path.Combine(dir.Path, "ssgo_20260804.err.log");

        Assert.Equal("[gui] started shadowsocks-go (pid 4242)\n", File.ReadAllText(outPath));
        Assert.Contains("something broke", File.ReadAllText(errPath));
        Assert.Equal((byte)'[', File.ReadAllBytes(outPath)[0]);
    }

    [Fact]
    public void RotatesWhenTheDayChanges()
    {
        using var dir = new TempDirectory();
        var now = new DateTime(2026, 8, 4, 23, 59, 0);

        using (var writer = new CoreLogWriter(dir.Path, 0, () => now))
        {
            writer.Enqueue(CoreLogStream.StdErr, "before midnight");
            writer.Flush();

            now = new DateTime(2026, 8, 5, 0, 0, 30);
            writer.Enqueue(CoreLogStream.StdErr, "after midnight");
            writer.Flush();
        }

        var first = File.ReadAllText(Path.Combine(dir.Path, "ssgo_20260804.err.log"));
        var second = File.ReadAllText(Path.Combine(dir.Path, "ssgo_20260805.err.log"));

        Assert.Contains("before midnight", first);
        Assert.DoesNotContain("after midnight", first);
        Assert.Contains("after midnight", second);
    }

    [Fact]
    public void DisposeWritesQueuedLinesWithoutAnExplicitFlush()
    {
        using var dir = new TempDirectory();

        using (var writer = new CoreLogWriter(dir.Path, 0, () => new DateTime(2026, 8, 4, 10, 0, 0)))
            writer.Enqueue(CoreLogStream.StdOut, "queued line");

        Assert.Contains("queued line", File.ReadAllText(Path.Combine(dir.Path, "ssgo_20260804.out.log")));
    }

    [Fact]
    public void DropsFilesOlderThanTheRetentionWindow()
    {
        using var dir = new TempDirectory();
        var today = new DateTime(2026, 8, 13, 9, 0, 0);
        var expired = Path.Combine(dir.Path, "ssgo_20260701.out.log");
        var recent = Path.Combine(dir.Path, "ssgo_20260810.err.log");
        var foreign = Path.Combine(dir.Path, "notes.log");
        File.WriteAllText(expired, "old");
        File.WriteAllText(recent, "keep");
        File.WriteAllText(foreign, "not ours");

        using (var writer = new CoreLogWriter(dir.Path, 7, () => today))
        {
        }

        Assert.False(File.Exists(expired));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(foreign));
    }

    [Fact]
    public void RetentionZeroKeepsEveryFile()
    {
        using var dir = new TempDirectory();
        var ancient = Path.Combine(dir.Path, "ssgo_20200101.err.log");
        File.WriteAllText(ancient, "still here");

        using (var writer = new CoreLogWriter(dir.Path, 0, () => new DateTime(2026, 8, 13)))
        {
        }

        Assert.True(File.Exists(ancient));
    }

    [Fact]
    public void FileNamesMatchTheFormerServiceLayout()
    {
        var day = new DateTime(2026, 8, 3, 23, 30, 0);

        Assert.Equal("ssgo_20260803.out.log", CoreLogWriter.BuildFileName(day, CoreLogStream.StdOut));
        Assert.Equal("ssgo_20260803.err.log", CoreLogWriter.BuildFileName(day, CoreLogStream.StdErr));
    }

    [Fact]
    public async Task ConcurrentEnqueueAndFlush_DoesNotThrowOrDropLines()
    {
        using var dir = new TempDirectory();
        var now = new DateTime(2026, 8, 4, 14, 0, 0);

        using (var writer = new CoreLogWriter(dir.Path, 0, () => now))
        {
            var tasks = Enumerable.Range(0, 8).Select(t => Task.Run(() =>
            {
                for (var i = 0; i < 64; i++)
                {
                    writer.Enqueue(CoreLogStream.StdOut, $"t{t}-line-{i}");
                    if (i % 16 == 0)
                        writer.Flush();
                }
            })).ToArray();
            await Task.WhenAll(tasks);
            writer.Flush();
        }

        var lines = File.ReadAllLines(Path.Combine(dir.Path, "ssgo_20260804.out.log"));
        Assert.Equal(8 * 64, lines.Length);
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("ssgo-logs-").FullName;

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }
}