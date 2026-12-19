using System;
using System.IO;
using System.Threading.Tasks;
using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

/// <summary>
/// The fail-closed storage state machine: an unreadable subscriptions file must block
/// every write and keep the original bytes; a repaired file lifts the block; a failed
/// save rolls the in-memory list back. Runs against a temporary data root.
/// </summary>
[Collection("AppPaths")]
public sealed class SubscriptionStorageTests : IDisposable
{
    private readonly string _root;

    public SubscriptionStorageTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ssgui-tests-" + Guid.NewGuid().ToString("N"));
        AppPaths.UseDataRootForTests(_root);
        SubscriptionService.Reload();
    }

    public void Dispose()
    {
        // Reset the service while still redirected so no test touches the real profile.
        try { File.Delete(AppPaths.SubscriptionsFile); } catch { }
        SubscriptionService.Reload();
        AppPaths.UseDataRootForTests(null);
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static void WriteStorage(string text)
    {
        Directory.CreateDirectory(AppPaths.SubscriptionsDir);
        File.WriteAllText(AppPaths.SubscriptionsFile, text);
    }

    [Fact]
    public async Task UnreadableFile_BlocksAllWritesAndKeepsOriginalBytes()
    {
        const string corrupt = """{"v":1,"data":"not-base64"}""";
        WriteStorage(corrupt);
        SubscriptionService.Reload();

        Assert.True(SubscriptionService.IsReadOnly);
        Assert.NotEqual("", SubscriptionService.LoadError);

        Assert.False(SubscriptionService.Save());
        Assert.NotEqual("", SubscriptionService.SaveError);
        Assert.Null(SubscriptionService.Add("x", "https://example.com/sub"));
        Assert.False(SubscriptionService.Delete(new SubscriptionInfo()));
        Assert.Empty(SubscriptionService.All());

        var (ok, message) = await SubscriptionService.UpdateAsync(
            new SubscriptionInfo { Url = "https://example.com/sub" });
        Assert.False(ok);
        Assert.Equal(SubscriptionService.LoadError, message);

        Assert.Equal(corrupt, File.ReadAllText(AppPaths.SubscriptionsFile));
    }

    [Fact]
    public void RepairedFile_LiftsReadOnlyAndAllowsWrites()
    {
        WriteStorage("""{"v":1,"data":"not-base64"}""");
        SubscriptionService.Reload();
        Assert.True(SubscriptionService.IsReadOnly);

        WriteStorage("""{"Subscriptions":[]}""");
        SubscriptionService.Reload();
        Assert.False(SubscriptionService.IsReadOnly);

        var info = SubscriptionService.Add("x", "https://example.com/sub");
        Assert.NotNull(info);
        Assert.True(File.Exists(AppPaths.SubscriptionsFile));
        Assert.True(SubscriptionService.Delete(info));
        Assert.Empty(SubscriptionService.All());
    }

    [Fact]
    public void FailedSave_RollsBackAddAndDelete()
    {
        var info = SubscriptionService.Add("keep", "https://example.com/a");
        Assert.NotNull(info);

        // Make the target unwritable: a directory now occupies the file's path, so the
        // atomic swap throws and Save reports failure without touching the list on disk.
        File.Delete(AppPaths.SubscriptionsFile);
        Directory.CreateDirectory(AppPaths.SubscriptionsFile);

        Assert.Null(SubscriptionService.Add("new", "https://example.com/b"));
        Assert.Single(SubscriptionService.All());

        Assert.False(SubscriptionService.Delete(info));
        var remaining = Assert.Single(SubscriptionService.All());
        Assert.Equal("keep", remaining.Name);
        Assert.NotEqual("", SubscriptionService.SaveError);
    }
}