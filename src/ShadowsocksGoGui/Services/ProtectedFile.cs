using System;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShadowsocksGoGui.Services;

/// <summary>Result of a protect/unprotect operation; failures never contain the payload.</summary>
public readonly record struct ProtectedFileResult(bool Success, string Text, string Error)
{
    public static ProtectedFileResult Ok(string text) => new(true, text, "");
    public static ProtectedFileResult Fail(string error) => new(false, "", error);
}

/// <summary>
/// Encrypts secret-bearing JSON (subscriptions.json) with Windows DPAPI under the
/// current user. On other platforms it is a pass-through; those builds still rely on
/// 0600 file modes and will move to Keychain/libsecret separately.
/// </summary>
public static class ProtectedFile
{
    private static readonly byte[] Entropy = "ShadowsocksGoGui/subscriptions/v1"u8.ToArray();

    public static ProtectedFileResult Protect(string plaintext)
    {
        if (plaintext.Length == 0)
            return ProtectedFileResult.Ok("");
        if (!OperatingSystem.IsWindows())
            return ProtectedFileResult.Ok(plaintext);
        try
        {
            var cipher = ProtectWindows(Encoding.UTF8.GetBytes(plaintext));
            return ProtectedFileResult.Ok(JsonSerializer.Serialize(new Envelope
            {
                Version = 1,
                Data = Convert.ToBase64String(cipher),
            }, AppJsonContext.Compact.Envelope));
        }
        catch (Exception ex)
        {
            // Never fall back to plaintext when the user asked for protected storage.
            return ProtectedFileResult.Fail("DPAPI encryption failed: " + ex.GetType().Name);
        }
    }

    public static ProtectedFileResult Unprotect(string text)
    {
        if (text.Length == 0)
            return ProtectedFileResult.Ok("");

        // A protected envelope must never be mistaken for plaintext, even on a
        // non-Windows machine where it cannot be decrypted.
        if (!TryReadEnvelope(text, out var data, out var envelopeError))
        {
            if (envelopeError.Length > 0)
                return ProtectedFileResult.Fail(envelopeError);
            return ProtectedFileResult.Ok(text);
        }

        if (!OperatingSystem.IsWindows())
            return ProtectedFileResult.Fail(
                "This subscription file was protected with Windows DPAPI and cannot be decrypted on this platform.");

        try
        {
            var cipher = Convert.FromBase64String(data);
            return ProtectedFileResult.Ok(Encoding.UTF8.GetString(UnprotectWindows(cipher)));
        }
        catch (Exception ex)
        {
            return ProtectedFileResult.Fail("DPAPI decryption failed: " + ex.GetType().Name);
        }
    }

    private static bool TryReadEnvelope(string text, out string data, out string error)
    {
        data = "";
        error = "";

        JsonDocument doc;
        try
        {
            var trimmed = text.StartsWith('\uFEFF') ? text.TrimStart('\uFEFF') : text;
            doc = JsonDocument.Parse(trimmed);
        }
        catch (JsonException)
        {
            return false; // ordinary plaintext that is not JSON
        }

        using (doc)
        {
            try
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("v", out var version))
                    return false; // legacy plaintext wrapper

                if (version.ValueKind != JsonValueKind.Number || version.GetInt32() != 1)
                {
                    error = "Unsupported protected subscription file version.";
                    return false;
                }

                if (!root.TryGetProperty("data", out var payload) ||
                    payload.ValueKind != JsonValueKind.String)
                {
                    error = "Protected subscription file is missing its payload.";
                    return false;
                }

                data = payload.GetString() ?? "";
                if (data.Length == 0)
                {
                    error = "Protected subscription file has an empty payload.";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = "Protected subscription file is malformed: " + ex.GetType().Name;
                return false;
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static byte[] ProtectWindows(byte[] data) =>
        ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static byte[] UnprotectWindows(byte[] data) =>
        ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);

    internal sealed class Envelope
    {
        [JsonPropertyName("v")]
        public int Version { get; set; }

        [JsonPropertyName("data")]
        public string Data { get; set; } = "";
    }
}
