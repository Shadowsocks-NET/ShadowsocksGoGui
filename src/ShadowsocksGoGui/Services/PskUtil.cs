using System;
using System.Buffers;
using System.Security.Cryptography;

namespace ShadowsocksGoGui.Services;

public static class PskUtil
{
    public const string Aes128 = "2022-blake3-aes-128-gcm";
    public const string Aes256 = "2022-blake3-aes-256-gcm";

    public static int ExpectedKeyLength(string protocol) => protocol switch
    {
        Aes128 => 16,
        Aes256 => 32,
        _ => 0,
    };

    public static string Generate(string protocol)
    {
        var len = ExpectedKeyLength(protocol);
        if (len == 0)
            len = 16;
        Span<byte> bytes = stackalloc byte[len];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes);
    }

    /// <summary>Returns the decoded byte length, or -1 when the value is not valid standard base64.</summary>
    public static int DecodedLength(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            return 0;

        var span = base64.AsSpan();
        // Go's base64.StdEncoding rejects spaces/tabs, whereas .NET silently ignores whitespace.
        foreach (var c in span)
        {
            if (char.IsWhiteSpace(c))
                return -1;
        }

        if ((span.Length & 3) != 0)
            return -1;

        var maxDecoded = (span.Length / 4) * 3;
        byte[]? rented = null;
        var dst = maxDecoded <= 256
            ? stackalloc byte[maxDecoded]
            : (rented = ArrayPool<byte>.Shared.Rent(maxDecoded)).AsSpan(0, maxDecoded);
        try
        {
            return Convert.TryFromBase64Chars(span, dst, out var bytesWritten) ? bytesWritten : -1;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }
}
