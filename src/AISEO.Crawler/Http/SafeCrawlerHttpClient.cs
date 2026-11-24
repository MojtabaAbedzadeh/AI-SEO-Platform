using System.Net;
using System.Net.Sockets;
using System.Text;
using AISEO.Crawler.Security;

namespace AISEO.Crawler.Http;

public interface IPinnedHttpMessageHandlerFactory
{
    HttpMessageHandler Create(Uri target, IReadOnlyList<IPAddress> validatedAddresses);
}

public sealed class PinnedSocketsHttpMessageHandlerFactory : IPinnedHttpMessageHandlerFactory
{
    public HttpMessageHandler Create(Uri target, IReadOnlyList<IPAddress> validatedAddresses)
    {
        if (validatedAddresses.Count == 0)
            throw new ArgumentException("At least one validated address is required.", nameof(validatedAddresses));

        var expectedHost = target.IdnHost;
        var expectedPort = target.Port;
        var addresses = validatedAddresses.ToArray();

        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.GZip |
                                     DecompressionMethods.Deflate |
                                     DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            MaxResponseHeadersLength = 64,
            PooledConnectionLifetime = TimeSpan.Zero,
            ConnectCallback = async (context, cancellationToken) =>
            {
                if (!string.Equals(context.DnsEndPoint.Host, expectedHost, StringComparison.OrdinalIgnoreCase) ||
                    context.DnsEndPoint.Port != expectedPort)
                    throw new HttpRequestException("The requested endpoint does not match the validated host and port.");

                Exception? lastError = null;
                foreach (var address in addresses)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!CrawlTargetValidator.IsPublicAddress(address))
                        throw new HttpRequestException("A non-public address cannot be used for an outbound crawl connection.");

                    var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                    {
                        NoDelay = true
                    };

                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(address, expectedPort), cancellationToken);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (Exception ex) when (ex is SocketException or OperationCanceledException)
                    {
                        socket.Dispose();
                        if (ex is OperationCanceledException)
                            throw;
                        lastError = ex;
                    }
                }

                throw new HttpRequestException("Could not connect to any validated IP address.", lastError);
            }
        };
    }
}

public sealed record CrawlerFetchOptions
{
    public int MaxRedirects { get; init; } = 5;
    public int MaxResponseBytes { get; init; } = 2 * 1024 * 1024;
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public string UserAgent { get; init; } = "AISEO-Crawler/1.0 (+https://example.invalid/crawler)";
}

public sealed record CrawlerFetchResult(
    bool Success,
    HttpStatusCode? StatusCode,
    Uri? FinalUri,
    string? ContentType,
    byte[]? Content,
    int RedirectCount,
    string? ErrorCode,
    string? ErrorMessage);

/// <summary>
/// Performs bounded GET requests. Every hop is DNS-validated and connected
/// directly to one of the validated IPs. Redirects are handled manually.
/// </summary>
public sealed class SafeCrawlerHttpClient(
    CrawlTargetValidator targetValidator,
    IPinnedHttpMessageHandlerFactory handlerFactory,
    CrawlerFetchOptions? options = null)
{
    private readonly CrawlerFetchOptions _options = options ?? new CrawlerFetchOptions();

    public async Task<CrawlerFetchResult> FetchAsync(
        string inputUrl,
        CancellationToken cancellationToken = default)
    {
        if (_options.MaxRedirects is < 0 or > 10)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxRedirects must be between 0 and 10.");
        if (_options.MaxResponseBytes is < 1 or > 10 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxResponseBytes must be between 1 byte and 10 MiB.");
        if (_options.RequestTimeout <= TimeSpan.Zero || _options.RequestTimeout > TimeSpan.FromMinutes(2))
            throw new ArgumentOutOfRangeException(nameof(options), "RequestTimeout must be positive and no greater than two minutes.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.RequestTimeout);
        var ct = timeout.Token;

        if (!Uri.TryCreate(inputUrl?.Trim(), UriKind.Absolute, out var currentUri))
            return Failure("INVALID_URL", "A valid absolute URL is required.");

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var redirects = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            if (!visited.Add(currentUri.AbsoluteUri))
                return Failure("REDIRECT_LOOP", "The target returned a redirect loop.", currentUri, redirects);

            var validation = await targetValidator.ValidateAsync(currentUri.AbsoluteUri, ct);
            if (!validation.IsAllowed || validation.Uri is null)
                return Failure(validation.ErrorCode ?? "TARGET_REJECTED",
                    validation.ErrorMessage ?? "The target URL was rejected.", currentUri, redirects);

            currentUri = validation.Uri;
            if (currentUri.Port is not (80 or 443))
                return Failure("PORT_NOT_ALLOWED", "The crawler only connects to public HTTP and HTTPS ports 80 and 443.", currentUri, redirects);

            using var handler = handlerFactory.Create(currentUri, validation.ResolvedAddresses);
            using var client = new HttpClient(handler, disposeHandler: false)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            request.Headers.UserAgent.ParseAdd(_options.UserAgent);
            request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.1");

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

            if (IsRedirect(response.StatusCode))
            {
                if (redirects >= _options.MaxRedirects)
                    return Failure("REDIRECT_LIMIT_EXCEEDED", "The target exceeded the configured redirect limit.", currentUri, redirects);

                var location = response.Headers.Location;
                if (location is null)
                    return Failure("REDIRECT_WITHOUT_LOCATION", "The redirect response did not include a Location header.", currentUri, redirects);

                if (!Uri.TryCreate(currentUri, location, out var nextUri))
                    return Failure("INVALID_REDIRECT", "The target returned an invalid redirect URL.", currentUri, redirects);

                currentUri = nextUri;
                redirects++;
                continue;
            }

            var contentType = response.Content.Headers.ContentType?.MediaType;
            if (contentType is not null &&
                !contentType.Equals("text/html", StringComparison.OrdinalIgnoreCase) &&
                !contentType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
                return new CrawlerFetchResult(false, response.StatusCode, currentUri, contentType,
                    null, redirects, "UNSUPPORTED_CONTENT_TYPE", "The response is not HTML or XHTML.");

            var declaredLength = response.Content.Headers.ContentLength;
            if (declaredLength > _options.MaxResponseBytes)
                return Failure("RESPONSE_TOO_LARGE", "The response exceeds the configured size limit.", currentUri, redirects, response.StatusCode);

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            await using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            while (true)
            {
                var read = await stream.ReadAsync(chunk.AsMemory(), ct);
                if (read == 0)
                    break;

                if (buffer.Length + read > _options.MaxResponseBytes)
                    return Failure("RESPONSE_TOO_LARGE", "The response exceeds the configured size limit.", currentUri, redirects, response.StatusCode);

                await buffer.WriteAsync(chunk.AsMemory(0, read), ct);
            }

            return new CrawlerFetchResult(
                response.IsSuccessStatusCode,
                response.StatusCode,
                currentUri,
                contentType,
                buffer.ToArray(),
                redirects,
                response.IsSuccessStatusCode ? null : "HTTP_ERROR",
                response.IsSuccessStatusCode ? null : $"The target returned HTTP {(int)response.StatusCode}.");
        }
    }

    private static bool IsRedirect(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently or
            HttpStatusCode.Redirect or
            HttpStatusCode.RedirectMethod or
            HttpStatusCode.TemporaryRedirect or
            HttpStatusCode.PermanentRedirect;

    private static CrawlerFetchResult Failure(
        string code,
        string message,
        Uri? uri = null,
        int redirects = 0,
        HttpStatusCode? status = null) =>
        new(false, status, uri, null, null, redirects, code, message);
}
