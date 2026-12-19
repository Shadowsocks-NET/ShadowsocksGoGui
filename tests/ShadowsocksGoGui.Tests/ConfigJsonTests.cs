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

    [Fact]
    public void RoundTrip_PreservesNumericAndStringUnixListenerOwnerGroup()
    {
        const string json = """
            {
              "servers": [
                {
                  "name": "unix-srv",
                  "protocol": "socks5",
                  "unixListeners": [
                    { "network": "unix", "address": "/tmp/a.sock", "owner": "1000", "group": 2000 },
                    { "network": "unix", "address": "/tmp/b.sock", "owner": "nobody", "group": "nogroup" }
                  ]
                }
              ]
            }
            """;

        var cfg = ConfigJson.Parse(json);
        var serialized = ConfigJson.Serialize(cfg);
        var reloaded = ConfigJson.Parse(serialized);

        var listeners = reloaded.Servers[0].UnixListeners;
        Assert.Equal(2, listeners.Count);
        Assert.Equal("1000", listeners[0].Owner);
        Assert.Equal("2000", listeners[0].Group);
        Assert.Equal("nobody", listeners[1].Owner);
        Assert.Equal("nogroup", listeners[1].Group);

        using var doc = JsonDocument.Parse(serialized);
        var first = doc.RootElement.GetProperty("servers")[0].GetProperty("unixListeners")[0];
        Assert.Equal(JsonValueKind.Number, first.GetProperty("owner").ValueKind);
        Assert.Equal(1000, first.GetProperty("owner").GetInt32());
        Assert.Equal(JsonValueKind.Number, first.GetProperty("group").ValueKind);
        Assert.Equal(2000, first.GetProperty("group").GetInt32());
    }

    [Fact]
    public void RoundTrip_PreservesUnknownFieldsOnZeroValuedNestedObjects()
    {
        const string json = """
            {
              "stats": { "futureStatsOption": "keep-me" },
              "servers": [
                {
                  "name": "s1",
                  "protocol": "socks5",
                  "socks5": { "futureSocks5Flag": true },
                  "tcpListeners": [
                    { "network": "tcp", "address": "127.0.0.1:1080" }
                  ]
                }
              ]
            }
            """;

        var cfg = ConfigJson.Parse(json);
        var serialized = ConfigJson.Serialize(cfg);

        using var doc = JsonDocument.Parse(serialized);
        Assert.True(doc.RootElement.TryGetProperty("stats", out var stats));
        Assert.Equal("keep-me", stats.GetProperty("futureStatsOption").GetString());

        var socks5 = doc.RootElement.GetProperty("servers")[0].GetProperty("socks5");
        Assert.True(socks5.GetProperty("futureSocks5Flag").GetBoolean());
    }

    [Fact]
    public void Serialize_OmitsUnusedProtocolSelectionInClientGroup()
    {
        var cfg = new ConfigFile();
        var group = new ClientGroupConfig { Name = "tcp-only" };
        group.Tcp.Clients.Add("c1");
        cfg.ClientGroups.Add(group);

        var json = ConfigJson.Serialize(cfg);
        using var doc = JsonDocument.Parse(json);
        var g = doc.RootElement.GetProperty("clientGroups")[0];

        Assert.True(g.TryGetProperty("tcp", out _));
        Assert.False(g.TryGetProperty("udp", out _));
    }

    [Fact]
    public void Listeners_HaveProtocolAppropriateDefaultNetworks()
    {
        Assert.Equal("tcp", new TcpListenerConfig().Network);
        Assert.Equal("udp", new UdpListenerConfig().Network);
        Assert.Equal("unix", new UnixListenerConfig().Network);
    }

    [Fact]
    public void Parse_StripsNullElementsAndSuppressesAnyChanged()
    {
        var threadId = Environment.CurrentManagedThreadId;
        var fired = 0;
        void Handler(object? _, EventArgs __)
        {
            if (Environment.CurrentManagedThreadId == threadId)
                Interlocked.Increment(ref fired);
        }
        CfgObject.AnyChanged += Handler;
        try
        {
            const string json = """
                {
                  "servers": [null, { "name": "s1", "protocol": "socks5" }],
                  "clients": [null]
                }
                """;
            var cfg = ConfigJson.Parse(json);

            Assert.Single(cfg.Servers);
            Assert.Empty(cfg.Clients);
            Assert.Equal(0, fired);
        }
        finally
        {
            CfgObject.AnyChanged -= Handler;
        }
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
