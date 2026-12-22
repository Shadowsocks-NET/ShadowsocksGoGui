using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using ShadowsocksGoGui.Models;

namespace ShadowsocksGoGui.Services;

/// <summary>
/// Source-generated System.Text.Json metadata for every serialized model in the application,
/// allowing reflection-based JSON serialization to be disabled completely at publish time.
/// </summary>
[JsonSerializable(typeof(ConfigFile))]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(RuleSetService.LibraryFile))]
[JsonSerializable(typeof(SubscriptionService.Wrapper))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(ServerStats))]
[JsonSerializable(typeof(SystemProxyService.ProxySnapshot))]
[JsonSerializable(typeof(ProtectedFile.Envelope))]
internal sealed partial class AppJsonContext : JsonSerializerContext
{
    public static AppJsonContext Compact { get; } = new(new JsonSerializerOptions());

    public static AppJsonContext Indented { get; } = new(new JsonSerializerOptions
    {
        WriteIndented = true,
    });

    public static AppJsonContext ConfigRead { get; } = new(new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    });

    public static AppJsonContext StatsRead { get; } = new(new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    });
}
