using System.Net;
using System.Net.Http.Headers;

namespace Pathly.Core.Checking;

public static class PathlyHttp
{
    /// <summary>Default TLS validation, no cookies, and no credentials: Windows sign-in details are never sent.</summary>
    public static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            UseCookies = false,
            Credentials = null,
            PreAuthenticate = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            MaxConnectionsPerServer = 8,
            MaxResponseDrainSize = 16 * 1024, // closing the connection is cheaper than draining a body nobody wants
        }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Pathly", typeof(HttpProbe).Assembly.GetName().Version!.ToString(2)));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return client;
    }

    public static CheckResult Describe(HttpStatusCode code) => (int)code switch
    {
        >= 200 and < 300 => new CheckResult(Availability.Online),
        401 or 407 => new CheckResult(Availability.AuthenticationRequired, $"The server requires you to sign in (HTTP {(int)code})."),
        403 => new CheckResult(Availability.AccessDenied, "The server refused access (HTTP 403)."),
        404 or 410 => new CheckResult(Availability.Missing, $"The server has nothing at this address (HTTP {(int)code})."),
        408 or 504 => new CheckResult(Availability.TimedOut, $"The server timed out (HTTP {(int)code})."),
        429 => new CheckResult(Availability.Error, "The server is limiting requests. Try again later (HTTP 429)."),
        >= 300 and < 400 => new CheckResult(Availability.Error, $"The server redirects somewhere Pathly can’t safely follow (HTTP {(int)code})."),
        >= 500 => new CheckResult(Availability.Error, $"The server has a problem (HTTP {(int)code})."),
        _ => new CheckResult(Availability.Error, $"The server answered with HTTP {(int)code}."),
    };

    public static CheckResult Describe(HttpRequestException e) => e.HttpRequestError switch
    {
        HttpRequestError.NameResolutionError => new CheckResult(Availability.NetworkUnavailable, "The server name can’t be found."),
        HttpRequestError.ConnectionError => new CheckResult(Availability.NetworkUnavailable, "The server can’t be reached."),
        HttpRequestError.SecureConnectionError => new CheckResult(Availability.Error, "The secure connection failed. The site’s certificate may not be trusted."),
        HttpRequestError.ProxyTunnelError => new CheckResult(Availability.NetworkUnavailable, "The network proxy refused the connection."),
        _ => new CheckResult(Availability.Error, "The server sent an unusable response."),
    };
}

public sealed class HttpProbe(HttpClient client)
{
    public async Task<CheckResult> ProbeAsync(Uri url, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            CheckResult? head = null;
            try
            {
                using var response = await SendAsync(HttpMethod.Head, url, limit.Token).ConfigureAwait(false);
                head = Interpret(url, response);
                // Many servers reject or mishandle HEAD, so only trust answers a GET would not improve on.
                if (head.Status is Availability.Online or Availability.AuthenticationRequired ||
                    response.StatusCode is HttpStatusCode.Gone or HttpStatusCode.TooManyRequests) return head;
            }
            catch (HttpRequestException e) when (e.HttpRequestError is HttpRequestError.InvalidResponse or HttpRequestError.ResponseEnded or HttpRequestError.Unknown) { }

            using var get = await SendAsync(HttpMethod.Get, url, limit.Token).ConfigureAwait(false);
            return Interpret(url, get);
        }
        catch (HttpRequestException e) { return PathlyHttp.Describe(e); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new CheckResult(Availability.TimedOut, "The server took too long to respond.");
        }
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri url, CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, url);
        if (method == HttpMethod.Get) request.Headers.Range = new RangeHeaderValue(0, 0); // one byte, not the file
        return client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static CheckResult Interpret(Uri requested, HttpResponseMessage response)
    {
        var headers = response.Content.Headers;
        // An empty file can't satisfy "first byte", but it is there.
        var emptyFile = response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && headers.ContentRange?.Length is 0;
        var result = emptyFile ? new CheckResult(Availability.Online) : PathlyHttp.Describe(response.StatusCode);
        if (result.Status != Availability.Online) return result;

        var final = response.RequestMessage?.RequestUri ?? requested;
        var size = emptyFile ? 0 : response.StatusCode == HttpStatusCode.PartialContent ? headers.ContentRange?.Length : headers.ContentLength;
        return result with
        {
            Size = size,
            Modified = headers.LastModified?.LocalDateTime,
            ContentType = headers.ContentType?.MediaType,
            RemoteName = NameFor(requested, final, headers.ContentDisposition),
            Detail = string.Equals(final.Host, requested.Host, StringComparison.OrdinalIgnoreCase) ? null : $"Redirects to {final.Host}.",
        };
    }

    internal static string NameFor(Uri requested, Uri final, ContentDispositionHeaderValue? disposition)
    {
        var declared = (disposition?.FileNameStar ?? disposition?.FileName)?.Trim('"', ' ');
        if (!string.IsNullOrWhiteSpace(declared)) return declared;
        var finalName = LastSegment(final);
        return Path.HasExtension(finalName) ? finalName : LastSegment(requested) is { Length: > 0 } name ? name : finalName.Length > 0 ? finalName : requested.Host;
    }

    public static string LastSegment(Uri url) => Uri.UnescapeDataString(url.Segments[^1].Trim('/'));
}
