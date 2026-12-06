using System;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShadowsocksGoGui.Services;

/// <summary>
/// Encrypts secret-bearing JSON (subscriptions.json) with Windows DPAPI under the
/// current user. On other platforms it is a pass-through; those builds still rely on
/// 0600 file modes and will move to Keychain/libsecret separately.
/// </summary>
public static class ProtectedFile
{
    private static readonly byte[] Entropy =
        Encoding.UTF8.GetBytes("ShadowsocksGoGui/subscriptions/v1");

    public static string Protect(string plaintext)
    {
        if (!OperatingSystem.IsWindows() || plaintext.Length == 0)
            return plaintext;
        try
        {
            var cipher = ProtectWindows(Encoding.UTF8.GetBytes(plaintext));
            return JsonSerializer.Serialize(new Envelope
            {
                Version = 1,
                Data = Convert.ToBase64String(cipher),
            });
        }
        catch
        {
            // A failed DPAPI call must not make the subscription list unsavable.
            return plaintext;
        }
    }

    public static string Unprotect(string text)
    {
        if (!OperatingSystem.IsWindows() || text.Length == 0)
            return text;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("v", out var version) ||
                version.GetInt32() != 1 ||
                !root.TryGetProperty("data", out var data))
                return text; // legacy plaintext wrapper

            var cipher = Convert.FromBase64String(data.GetString() ?? "");
            return Encoding.UTF8.GetString(UnprotectWindows(cipher));
        }
        catch
        {
            return text;
        }
    }

    [SupportedOSPlatform("windows")]
    private static byte[] ProtectWindows(byte[] data) =>
        ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static byte[] UnprotectWindows(byte[] data) =>
        ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);

    private sealed class Envelope
    {
        [JsonPropertyName("v")]
        public int Version { get; set; }

        [JsonPropertyName("data")]
        public string Data { get; set; } = "";
    }
}
