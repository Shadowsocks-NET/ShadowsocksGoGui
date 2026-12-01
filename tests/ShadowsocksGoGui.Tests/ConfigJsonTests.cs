using System.Text.Json;
using ShadowsocksGoGui.Models;
using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class ConfigJsonTests
{
    private const string Sample = """
    {
      "servers": [
        {
          "name": "s1",
          "listen": "127.0.0.1:8388",
          "protocol": "2022-blake3-aes-128-gcm",
          "psk": "AAECAwQFBgcICQoLDA0ODw==",
          "futureFlag": true
        }
      ],
      "unknownTopLevel": { "a": 1, "b": [1, 2, 3] }
    }
    """;

    [Fact]
    public void RoundTrip_PreservesUnknownFields()
    {
        var config = ConfigJson.Parse(Sample);
        var json = ConfigJson.Serialize(config);

        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("unknownTopLevel", out var extra));
        Assert.Equal(1, extra.GetProperty("a").GetInt32());
        Assert.Equal(3, extra.GetProperty("b").GetArrayLength());

        var server = doc.RootElement.GetProperty("servers")[0];
        Assert.True(server.TryGetProperty("futureFlag", out var flag));
        Assert.True(flag.GetBoolean());
    }

    [Fact]
    public void RoundTrip_KeepsKnownFields()
    {
        var config = ConfigJson.Parse(Sample);
        var again = ConfigJson.Parse(ConfigJson.Serialize(config));

        var server = Assert.Single(again.Servers);
        Assert.Equal("s1", server.Name);
        Assert.Equal("127.0.0.1:8388", server.Listen);
        Assert.Equal("2022-blake3-aes-128-gcm", server.Protocol);
    }

    [Fact]
    public void Save_LeavesNoTemporaryFile()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "profile.json");

        ConfigJson.Save(path, ConfigJson.Parse(Sample));

        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Save_KeepsPreviousVersionAsBackup()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "profile.json");

        ConfigJson.Save(path, ConfigJson.Parse(Sample));
        var first = File.ReadAllText(path);

        var changed = ConfigJson.Parse(Sample);
        changed.Servers[0].Name = "renamed";
        ConfigJson.Save(path, changed);

        // The second write must not destroy the first one: that is what protects users from a
        // crash in the middle of an autosave.
        Assert.True(File.Exists(path + ".bak"));
        Assert.Equal(first, File.ReadAllText(path + ".bak"));
        Assert.Contains("renamed", File.ReadAllText(path));
    }

    [Fact]
    public void Save_CreatesMissingDirectory()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "nested", "profile.json");

        ConfigJson.Save(path, ConfigJson.Parse(Sample));

        Assert.True(File.Exists(path));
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
