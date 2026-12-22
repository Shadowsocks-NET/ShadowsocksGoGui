using System;
using System.Collections.Frozen;

namespace ShadowsocksGoGui.Models;

public static class Protocols
{
    public const string Direct = "direct";
    public const string Tproxy = "tproxy";
    public const string Redirect = "redirect";
    public const string Socks5 = "socks5";
    public const string Http = "http";
    public const string None = "none";
    public const string Plain = "plain";

    public static readonly string[] ServerProtocols =
    [
        "2022-blake3-aes-128-gcm", "2022-blake3-aes-256-gcm",
        "socks5", "http", "direct", "tproxy", "redirect", "none", "plain",
    ];

    public static readonly string[] ClientProtocols =
    [
        "2022-blake3-aes-128-gcm", "2022-blake3-aes-256-gcm",
        "socks5", "http", "direct", "none", "plain",
    ];

    private static readonly FrozenSet<string> ServerProtocolSet = ServerProtocols.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> ClientProtocolSet = ClientProtocols.ToFrozenSet(StringComparer.Ordinal);

    public static bool IsKnownServerProtocol(string? protocol) => protocol is not null && ServerProtocolSet.Contains(protocol);
    public static bool IsKnownClientProtocol(string? protocol) => protocol is not null && ClientProtocolSet.Contains(protocol);

    public static bool IsSs2022(string? protocol) =>
        protocol is "2022-blake3-aes-128-gcm" or "2022-blake3-aes-256-gcm";

    public static bool IsSocks5(string? protocol) => protocol == "socks5";
    public static bool IsHttp(string? protocol) => protocol == "http";
    public static bool IsDirect(string? protocol) => protocol is "direct";
    public static bool IsNone(string? protocol) => protocol is "none" or "plain";
    public static bool IsProxy(string? protocol) => IsSs2022(protocol) || IsSocks5(protocol) || IsHttp(protocol) || IsNone(protocol);
}
