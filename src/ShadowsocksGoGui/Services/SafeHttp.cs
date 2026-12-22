using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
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
    private const int MaxCachedClients = 12;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan RouteTimeout = TimeSpan.FromSeconds(20);

    private static readonly ConcurrentDictionary<string, HttpClient> ClientsByRoute = new(StringComparer.OrdinalIgnoreCase);

    internal static Func<ProxyRoute, Uri, HttpCompletionOption, CancellationToken, Task<HttpResponseMessage>>? SendOverrideForTests { get; set; }

    private static HttpClient GetClientForRoute(Uri? proxyUri)
    {
        var key = proxyUri?.AbsoluteUri ?? "";
        if (ClientsByRoute.TryGetValue(key, out var existing))
            return existing;
        // Keep the route pool bounded if a user repeatedly edits local proxy ports.
        if (ClientsByRoute.Count >= MaxCachedClients)
            ClientsByRoute.Clear();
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
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed) || parsed.Host.Length == 0)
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
        string url, CancellationToken ct = default, long maxBytes = DefaultMaxStringBytes, TimeSpan? timeout = null, string? accept = null)
    {
        using var response = await SendAsync(url, HttpCompletionOption.ResponseHeadersRead, ct, timeout, accept)
            .ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is { } contentLength && contentLength > maxBytes)
            throw new InvalidDataException($"Response exceeds the {AtomicFile.FormatByteLimit(maxBytes)} limit.");

        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var initialCap = response.Content.Headers.ContentLength is > 0 and <= 4 * 1024 * 1024
            ? (int)response.Content.Headers.ContentLength.Value
            : 4096;
        await using var buffer = new MemoryStream(initialCap);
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

    internal static bool IsRedirect(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static Uri ResolveHttpsRedirect(Uri current, HttpResponseMessage response)
    {
        var location = response.Headers.Location
            ?? throw new HttpRequestException("Redirect response has no Location header.");
        Uri? next;
        if (location.IsAbsoluteUri)
        {
            next = location;
        }
        else if (!Uri.TryCreate(current, location, out next))
        {
            throw new HttpRequestException("Redirect response has an invalid Location header.");
        }
        if (!string.Equals(next.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Refusing to follow a redirect from https to a non-HTTPS URL.");
        return next;
    }

    /// <summary>
    /// Follows HTTPS redirects without downloading HTML page bodies, stopping as soon as
    /// <paramref name="stopWhen"/> returns true or the final non-redirect response arrives.
    /// </summary>
    internal static async Task<Uri> ResolveRedirectAsync(
        string url, Func<Uri, bool> stopWhen, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        if (!TryParseHttps(url, out var destination, out var error))
            throw new InvalidOperationException(error);

        return await ExecuteWithRouteFallbackAsync(
            destination,
            timeout ?? DefaultTimeout,
            ct,
            async (route, dest, attemptCt) =>
            {
                var current = dest;
                var sender = SendOverrideForTests;
                var client = sender is null ? GetClientForRoute(route.ProxyUri) : null;

                for (var hop = 0; hop <= MaxRedirects; hop++)
                {
                    using var response = sender is not null
                        ? await sender(route, current, HttpCompletionOption.ResponseHeadersRead, attemptCt).ConfigureAwait(false)
                        : await client!.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, attemptCt).ConfigureAwait(false);

                    if (IsRedirect(response.StatusCode))
                    {
                        current = ResolveHttpsRedirect(current, response);
                        if (stopWhen(current))
                            return current;
                        continue;
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        try { response.EnsureSuccessStatusCode(); }
                        catch (HttpRequestException ex) { throw new HttpStatusFailureException(ex); }
                    }

                    return response.RequestMessage?.RequestUri ?? current;
                }

                throw new HttpRequestException("Too many redirects.");
            }).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends a GET, following only https redirects and revalidating each hop.
    /// Transport and proxy-tunnel failures automatically fall back across
    /// <see cref="CoreWebProxy.GetRoutes"/> (<c>core</c> → <c>system</c> → <c>direct</c>).
    /// </summary>
    public static async Task<HttpResponseMessage> SendAsync(
        string url, HttpCompletionOption completion, CancellationToken ct = default, TimeSpan? timeout = null, string? accept = null)
    {
        if (!TryParseHttps(url, out var destination, out var error))
            throw new InvalidOperationException(error);

        return await ExecuteWithRouteFallbackAsync(
            destination,
            timeout ?? DefaultTimeout,
            ct,
            (route, dest, attemptCt) => SendViaRouteAsync(route, dest, completion, accept, attemptCt))
            .ConfigureAwait(false);
    }

    private static async Task<T> ExecuteWithRouteFallbackAsync<T>(
        Uri destination,
        TimeSpan totalTimeout,
        CancellationToken ct,
        Func<ProxyRoute, Uri, CancellationToken, Task<T>> operation)
    {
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
                    return await operation(route, destination, attemptCts.Token).ConfigureAwait(false);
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
                        try
                        {
                            await Task.Delay(250, totalCts.Token).ConfigureAwait(false);
                            continue;
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                        {
                            // Total timeout elapsed during retry backoff; report timeout cleanly below.
                        }
                    }

                    var reason = ex is OperationCanceledException ? "timed out" : RootMessage(ex);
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
        ProxyRoute route, Uri destination, HttpCompletionOption completion, string? accept, CancellationToken ct)
    {
        var uri = destination;
        var sender = SendOverrideForTests;
        var client = sender is null ? GetClientForRoute(route.ProxyUri) : null;

        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            HttpResponseMessage response;
            if (sender is not null)
            {
                response = await sender(route, uri, completion, ct).ConfigureAwait(false);
            }
            else if (string.IsNullOrEmpty(accept))
            {
                response = await client!.GetAsync(uri, completion, ct).ConfigureAwait(false);
            }
            else
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
                response = await client!.SendAsync(req, completion, ct).ConfigureAwait(false);
            }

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

            try
            {
                uri = ResolveHttpsRedirect(uri, response);
            }
            finally
            {
                response.Dispose();
            }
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

    internal static string RootMessage(Exception ex)
    {
        var root = ex.GetBaseException();
        return string.IsNullOrWhiteSpace(root.Message) ? root.GetType().Name : root.Message.Trim();
    }

    private sealed class HttpStatusFailureException(HttpRequestException inner) : Exception
    {
        public HttpRequestException Inner { get; } = inner;
    }

    public static string DescribeHost(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "(invalid URL)";
}
