using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ShadowsocksGoGui.Services;

/// <summary>
/// HTTPS-only HTTP helper with per-route proxy fallback (<c>core</c> → <c>system</c> → <c>direct</c>).
/// Redirects are followed manually so an https -> http downgrade can never happen silently;
/// every hop is revalidated.
/// </summary>
public static class SafeHttp
{
    private const int MaxRedirects = 5;
    private const long DefaultMaxStringBytes = 16L * 1024 * 1024;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan RouteTimeout = TimeSpan.FromSeconds(20);

    private static readonly ConcurrentDictionary<string, HttpClient> ClientsByRoute = new(StringComparer.OrdinalIgnoreCase);

    internal static Func<ProxyRoute, Uri, HttpCompletionOption, CancellationToken, Task<HttpResponseMessage>>? SendOverrideForTests { get; set; }

    private static HttpClient GetClientForRoute(Uri? proxyUri)
    {
        var key = proxyUri?.AbsoluteUri ?? "";
        return ClientsByRoute.GetOrAdd(key, static (_, proxy) => CreateClient(proxy), proxyUri);
    }

    private static HttpClient CreateClient(Uri? proxyUri)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(60),
            UseProxy = proxyUri is not null,
            Proxy = proxyUri is not null ? new WebProxy(proxyUri) : null,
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

    /// <summary>
    /// Sends a GET, following only https redirects and revalidating each hop.
    /// Transport and proxy-tunnel failures automatically fall back across
    /// <see cref="CoreWebProxy.GetRoutes"/> (<c>core</c> → <c>system</c> → <c>direct</c>).
    /// </summary>
    public static async Task<HttpResponseMessage> SendAsync(
        string url, HttpCompletionOption completion, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        if (!TryParseHttps(url, out var destination, out var error))
            throw new InvalidOperationException(error);

        var totalTimeout = timeout ?? DefaultTimeout;
        using var totalCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        totalCts.CancelAfter(totalTimeout);

        var routes = CoreWebProxy.GetRoutes(destination);
        var failures = new List<string>(routes.Count);
        Exception? lastError = null;

        for (var i = 0; i < routes.Count; i++)
        {
            var route = routes[i];
            var isLastRoute = i == routes.Count - 1;
            var maxAttempts = route.ProxyUri is not null ? 2 : 1;

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(totalCts.Token);
                if (!isLastRoute && totalTimeout > RouteTimeout)
                    attemptCts.CancelAfter(RouteTimeout);

                try
                {
                    return await SendViaRouteAsync(route, destination, completion, attemptCts.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (InvalidOperationException)
                {
                    // Security invariant violation (e.g., https -> http downgrade): never fall back.
                    throw;
                }
                catch (HttpStatusFailureException ex)
                {
                    // Origin server responded with an HTTP error (e.g. 404/403): not a proxy transport error.
                    throw ex.Inner;
                }
                catch (Exception ex)
                {
                    Diag.Exception($"SafeHttp.GET via {route.Name} (attempt {attempt}/{maxAttempts})", ex);
                    lastError = ex;

                    var canRetrySameRoute = attempt < maxAttempts &&
                                            !totalCts.IsCancellationRequested &&
                                            IsRetryableProxyError(ex);
                    if (canRetrySameRoute)
                    {
                        await Task.Delay(250, totalCts.Token).ConfigureAwait(false);
                        continue;
                    }

                    var reason = ex is TaskCanceledException ? "timed out" : RootMessage(ex);
                    failures.Add($"{route.Name}: {reason}");
                    break;
                }
            }

            if (totalCts.IsCancellationRequested)
                break;
        }

        if (failures.Count == 1 && lastError is HttpRequestException hre)
            throw hre;

        throw new HttpRequestException(string.Join("; ", failures), lastError);
    }

    private static async Task<HttpResponseMessage> SendViaRouteAsync(
        ProxyRoute route, Uri destination, HttpCompletionOption completion, CancellationToken ct)
    {
        var uri = destination;
        var sender = SendOverrideForTests;
        var client = sender is null ? GetClientForRoute(route.ProxyUri) : null;

        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            var response = sender is not null
                ? await sender(route, uri, completion, ct).ConfigureAwait(false)
                : await client!.GetAsync(uri, completion, ct).ConfigureAwait(false);

            if (!IsRedirect(response.StatusCode))
            {
                if (!response.IsSuccessStatusCode)
                {
                    try
                    {
                        response.EnsureSuccessStatusCode();
                    }
                    catch (HttpRequestException ex)
                    {
                        throw new HttpStatusFailureException(ex);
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

    private static bool IsRetryableProxyError(Exception ex) => ex switch
    {
        HttpRequestException hre => hre.HttpRequestError is HttpRequestError.ProxyTunnelError
            or HttpRequestError.ConnectionError
            or HttpRequestError.ResponseEnded,
        IOException => true,
        _ => false,
    };

    private static string RootMessage(Exception ex)
    {
        var cur = ex;
        while (cur.InnerException is not null)
            cur = cur.InnerException;
        return string.IsNullOrWhiteSpace(cur.Message) ? cur.GetType().Name : cur.Message.Trim();
    }

    private sealed class HttpStatusFailureException(HttpRequestException inner) : Exception
    {
        public HttpRequestException Inner { get; } = inner;
    }

    public static string DescribeHost(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "(invalid URL)";
}
