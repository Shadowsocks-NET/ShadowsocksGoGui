using System;
using System.Net;
using System.Net.Http;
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

    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            // Explicit proxy, set before the first request: the ambient DefaultProxy
            // caches WinINET state and would miss the proxy enabled during startup.
            Proxy = CoreWebProxy.Instance,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ShadowsocksGoGui/1.0");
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

    public static async Task<string> GetStringAsync(string url, CancellationToken ct = default)
    {
        using var response = await SendAsync(url, HttpCompletionOption.ResponseContentRead, ct)
            .ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Sends a GET, following only https redirects and revalidating each hop.</summary>
    public static async Task<HttpResponseMessage> SendAsync(
        string url, HttpCompletionOption completion, CancellationToken ct = default)
    {
        if (!TryParseHttps(url, out var uri, out var error))
            throw new InvalidOperationException(error);

        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            var response = await Client.GetAsync(uri, completion, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is not (>= 300 and < 400))
            {
                response.EnsureSuccessStatusCode();
                return response;
            }

            var location = response.Headers.Location;
            response.Dispose();
            if (location is null)
                throw new HttpRequestException("Redirect response has no Location header.");

            var next = location.IsAbsoluteUri ? location : new Uri(uri, location);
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
