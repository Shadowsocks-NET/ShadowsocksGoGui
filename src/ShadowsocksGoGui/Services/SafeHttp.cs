using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ShadowsocksGoGui.Services;

/// <summary>
/// HTTPS-only HTTP helper. Redirects are followed manually so an https -> http
/// downgrade can never happen silently; every hop is revalidated.
/// </summary>
public static class SafeHttp
{
    private const int MaxRedirects = 5;
    private const long DefaultMaxStringBytes = 16L * 1024 * 1024;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(45);

    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(60),
            // Explicit proxy, set before the first request: the ambient DefaultProxy
            // caches WinINET state and would miss the proxy enabled during startup.
            Proxy = CoreWebProxy.Instance,
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ShadowsocksGoGui/" + AppUpdateService.CurrentVersionText);
        return client;
    }

    public static bool TryParseHttps(string? url, out Uri uri, out string error)
    {
        uri = null!;
        error = "";
        if (string.IsNullOrWhiteSpace(url))
        {
            error = "URL is empty.";
            return false;
        }
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed))
        {
            error = "URL is not absolute.";
            return false;
        }
        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = "Only https:// URLs are allowed.";
            return false;
        }
        uri = parsed;
        return true;
    }

    public static async Task<string> GetStringAsync(
        string url, CancellationToken ct = default, long maxBytes = DefaultMaxStringBytes, TimeSpan? timeout = null)
    {
        using var response = await SendAsync(url, HttpCompletionOption.ResponseHeadersRead, ct, timeout)
            .ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is { } contentLength && contentLength > maxBytes)
            throw new InvalidDataException($"Response exceeds the {AtomicFile.FormatByteLimit(maxBytes)} limit.");

        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var buffer = new MemoryStream();
        await AtomicFile.CopyAsync(source, buffer, maxBytes, ct).ConfigureAwait(false);

        var encoding = ResolveEncoding(response.Content.Headers.ContentType?.CharSet);
        return encoding.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static Encoding ResolveEncoding(string? charSet)
    {
        if (string.IsNullOrWhiteSpace(charSet))
            return Encoding.UTF8;
        try
        {
            return Encoding.GetEncoding(charSet.Trim().Trim('"'));
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    private static bool IsRedirect(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    /// <summary>Sends a GET, following only https redirects and revalidating each hop.</summary>
    public static async Task<HttpResponseMessage> SendAsync(
        string url, HttpCompletionOption completion, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        if (!TryParseHttps(url, out var uri, out var error))
            throw new InvalidOperationException(error);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout ?? DefaultTimeout);
        var effectiveCt = timeoutCts.Token;

        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            var response = await Client.GetAsync(uri, completion, effectiveCt).ConfigureAwait(false);
            if (!IsRedirect(response.StatusCode))
            {
                if (!response.IsSuccessStatusCode)
                {
                    try
                    {
                        response.EnsureSuccessStatusCode();
                    }
                    finally
                    {
                        response.Dispose();
                    }
                }
                return response;
            }

            var location = response.Headers.Location;
            response.Dispose();
            if (location is null)
                throw new HttpRequestException("Redirect response has no Location header.");

            Uri? next;
            if (location.IsAbsoluteUri)
            {
                next = location;
            }
            else if (!Uri.TryCreate(uri, location, out next))
            {
                throw new HttpRequestException("Redirect response has an invalid Location header.");
            }
            if (!string.Equals(next.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Refusing to follow a redirect from https to a non-HTTPS URL.");
            uri = next;
        }

        throw new HttpRequestException("Too many redirects.");
    }

    public static string DescribeHost(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "(invalid URL)";
}
