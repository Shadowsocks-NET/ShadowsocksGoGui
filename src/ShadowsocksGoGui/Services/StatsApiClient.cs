using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ShadowsocksGoGui.Models;

namespace ShadowsocksGoGui.Services;

public class TrafficStats
{
    [JsonPropertyName("downlinkPackets")] public ulong DownlinkPackets { get; set; }
    [JsonPropertyName("downlinkBytes")] public ulong DownlinkBytes { get; set; }
    [JsonPropertyName("uplinkPackets")] public ulong UplinkPackets { get; set; }
    [JsonPropertyName("uplinkBytes")] public ulong UplinkBytes { get; set; }
    [JsonPropertyName("tcpSessions")] public ulong TcpSessions { get; set; }
    [JsonPropertyName("udpSessions")] public ulong UdpSessions { get; set; }

    public ulong TotalBytes => DownlinkBytes + UplinkBytes;
}

public sealed class UserStats : TrafficStats
{
    [JsonPropertyName("username")] public string Username { get; set; } = "";
}

public sealed class ServerStats : TrafficStats
{
    [JsonPropertyName("users")] public List<UserStats> Users { get; set; } = new();
}

public sealed class ApiResult<T>
{
    public bool Ok { get; init; }
    public string Error { get; init; } = "";
    public T? Value { get; init; }

    public static ApiResult<T> Success(T value) => new() { Ok = true, Value = value };
    public static ApiResult<T> Fail(string error) => new() { Ok = false, Error = error };
}

/// <summary>Client for the shadowsocks-go management API (<c>/api/ssm/v1</c>).</summary>
public static class StatsApiClient
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private static readonly string[] ByteUnits = ["B", "KB", "MB", "GB", "TB"];

    private static HttpClient CreateHttp()
    {
        var handler = new SocketsHttpHandler
        {
            // Local API polling must never follow the system proxy or redirects.
            UseProxy = false,
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(60),
            SslOptions =
            {
                RemoteCertificateValidationCallback = (sender, _, _, errors) =>
                {
                    if (errors == System.Net.Security.SslPolicyErrors.None)
                        return true;

                    // shadowsocks-go 的 API 常见自签证书，但只在本机回环地址上放行。
                    // 指向远端主机的 API 仍走系统默认校验，避免被中间人劫持统计接口。
                    var host = sender is System.Net.Security.SslStream ssl ? ssl.TargetHostName : "";
                    return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
                        || (System.Net.IPAddress.TryParse(host, out var ip) && System.Net.IPAddress.IsLoopback(ip));
                },
            },
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
    }

    // 每 5 秒轮询一次，复用同一个客户端；否则每次都会新建 handler 和连接池。
    private static readonly HttpClient Http = CreateHttp();

    /// <summary>Returns the API base URL (scheme://host:port + optional secret path), or null when not configured.</summary>
    public static string? GetBaseUrl(ApiConfig api)
    {
        if (!api.Enabled || api.Listeners.Count == 0)
            return null;

        ApiListenerConfig? listener = null;
        var address = "";
        foreach (var candidate in api.Listeners)
        {
            var trimmed = (candidate.Address ?? "").Trim();
            if (trimmed.Length > 0)
            {
                listener = candidate;
                address = trimmed;
                break;
            }
        }
        if (listener is null)
            return null;

        var scheme = listener.EnableTls ? "https" : "http";
        var defaultPort = listener.EnableTls ? "443" : "80";
        var (host, port) = SplitHostPort(address, defaultPort);
        if (string.IsNullOrEmpty(host) || host is "0.0.0.0" or "::" or "*" or "[::]")
            host = "127.0.0.1";
        if (!host.Contains('.') && host.Contains(':') && !host.StartsWith('['))
            host = "[" + host + "]";

        var secret = (api.SecretPath ?? "").Trim();
        var queryOrHash = secret.IndexOfAny(['?', '#']);
        if (queryOrHash >= 0)
            secret = secret[..queryOrHash];
        if (secret.Length > 0 && !secret.StartsWith('/'))
            secret = "/" + secret;
        secret = secret.TrimEnd('/');

        return $"{scheme}://{host}:{port}{secret}";
    }

    private static (string Host, string Port) SplitHostPort(string address, string defaultPort)
    {
        if (address.StartsWith(':'))
        {
            var p = address[1..];
            return ("127.0.0.1", p.Length > 0 ? p : defaultPort);
        }
        if (address.StartsWith('['))
        {
            var end = address.IndexOf(']');
            if (end > 0 && address.Length > end + 1 && address[end + 1] == ':')
            {
                var p = address[(end + 2)..];
                return (address[..(end + 1)], p.Length > 0 ? p : defaultPort);
            }
            return (address, defaultPort);
        }

        var firstColon = address.IndexOf(':');
        var lastColon = address.LastIndexOf(':');
        if (lastColon <= 0 || firstColon != lastColon)
            return (address, defaultPort);

        var port = address[(lastColon + 1)..];
        return (address[..lastColon], port.Length > 0 ? port : defaultPort);
    }

    private static string ScrubSecret(string? secretPath, string message)
    {
        var secret = (secretPath ?? "").Trim().Trim('/');
        return secret.Length > 0 ? message.Replace(secret, "***", StringComparison.Ordinal) : message;
    }

    public static async Task<ApiResult<List<string>>> GetServerNamesAsync(ApiConfig api, CancellationToken ct = default)
    {
        var baseUrl = GetBaseUrl(api);
        if (baseUrl is null)
            return ApiResult<List<string>>.Fail("API is disabled or has no listener.");
        try
        {
            var text = await Http.GetStringAsync($"{baseUrl}/api/ssm/v1/servers", ct);
            var names = JsonSerializer.Deserialize<List<string>>(text, Options) ?? new();
            return ApiResult<List<string>>.Success(names);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ApiResult<List<string>>.Fail(ScrubSecret(api.SecretPath, ex.Message));
        }
    }

    public static async Task<ApiResult<ServerStats>> GetServerStatsAsync(
        ApiConfig api, string serverName, bool clear = false, CancellationToken ct = default)
    {
        var baseUrl = GetBaseUrl(api);
        if (baseUrl is null)
            return ApiResult<ServerStats>.Fail("API is disabled or has no listener.");
        try
        {
            var url = $"{baseUrl}/api/ssm/v1/servers/{Uri.EscapeDataString(serverName)}/stats" + (clear ? "?clear=true" : "");
            var text = await Http.GetStringAsync(url, ct);
            var stats = JsonSerializer.Deserialize<ServerStats>(text, Options) ?? new ServerStats();
            return ApiResult<ServerStats>.Success(stats);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ApiResult<ServerStats>.Fail(ScrubSecret(api.SecretPath, ex.Message));
        }
    }

    public static string FormatBytes(ulong bytes)
    {
        double v = bytes;
        var i = 0;
        while (v >= 1024 && i < ByteUnits.Length - 1)
        {
            v /= 1024;
            i++;
        }
        return i == 0 ? $"{v:0} {ByteUnits[i]}" : $"{v:0.##} {ByteUnits[i]}";
    }
}
