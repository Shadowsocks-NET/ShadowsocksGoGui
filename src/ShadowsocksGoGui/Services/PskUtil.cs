using System;
using System.Security.Cryptography;
using ShadowsocksGoGui.Models;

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
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(len));
    }

    /// <summary>Returns the decoded byte length, or -1 when the value is not valid standard base64.</summary>
    public static int DecodedLength(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            return 0;
        try
        {
            return Convert.FromBase64String(base64).Length;
        }
        catch
        {
            return -1;
        }
    }
}
