using System.Collections.Concurrent;
using System.Text;
using AISEO.Crawler.Http;
using AISEO.Crawler.Robots;

namespace AISEO.Crawler.Sitemaps;

public sealed record SitemapUrlEntry(Uri Url, Uri SitemapUri);

public sealed record SitemapDiscoveryResult(
    IReadOnlyList<SitemapUrlEntry> Urls,
    int SitemapsFetched,
    int RejectedCount,
    IReadOnlyList<string> Errors);

/// <summary>
/// Discovers same-origin URLs from robots.txt declarations and conventional
/// sitemap paths. Nested sitemap indexes, documents, URLs and fetch bytes are
/// all bounded; every fetch uses the SSRF-safe crawler transport.
/// </summary>
public sealed class SitemapDiscoveryService(
    SafeCrawlerHttpClient httpClient,
    SitemapXmlParser parser,
    SitemapDiscoveryOptions? options = null)
{
    public const int MaximumSitemapBytes = 2 * 1024 * 1024;
    public const int MaximumSitemapsPerOrigin = 10;
    public const int MaximumUrlsPerOrigin = 10_000;

    private readonly SitemapDiscoveryOptions _options = options ?? new SitemapDiscoveryOptions();
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);

    public async Task<SitemapDiscoveryResult> DiscoverAsync(
        Uri pageUri,
        RobotsPolicy robotsPolicy,
        string userAgent = "AISEO-Crawler",
        CancellationToken cancellationToken = default)
    {
        _options.Validate();
        ArgumentNullException.ThrowIfNull(pageUri);
        ArgumentNullException.ThrowIfNull(robotsPolicy);

        var origin = GetOrigin(pageUri);
        var key = origin.GetLeftPart(UriPartial.Authority);
        if (_cache.TryGetValue(key, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
            return cached.Result;

        var gate = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_cache.TryGetValue(key, out cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
                return cached.Result;

            var result = await DiscoverCoreAsync(origin, robotsPolicy, userAgent, cancellationToken);
            var cacheMinutes = result.Errors.Count == 0
                ? _options.CacheMinutes
                : Math.Min(5, _options.CacheMinutes);
            _cache[key] = new CacheEntry(result, DateTimeOffset.UtcNow.Add(TimeSpan.FromMinutes(cacheMinutes)));
            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<SitemapDiscoveryResult> DiscoverCoreAsync(
        Uri origin,
        RobotsPolicy robotsPolicy,
        string userAgent,
        CancellationToken cancellationToken)
    {
        var pending = new Queue<(Uri Url, int Depth)>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var urls = new Dictionary<string, SitemapUrlEntry>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var rejected = 0;
        var fetched = 0;

        foreach (var sitemap in robotsPolicy.SitemapUrls
                     .Concat(new[]
                     {
                         new Uri(origin, "/sitemap.xml"),
                         new Uri(origin, "/sitemap_index.xml")
                     }))
        {
            if (visited.Count >= _options.MaxSitemapsPerOrigin)
            {
                rejected++;
                continue;
            }

            if (!IsSameOrigin(origin, sitemap) || !robotsPolicy.IsAllowed(sitemap, userAgent))
            {
                rejected++;
                continue;
            }

            if (visited.Add(Normalize(sitemap)))
                pending.Enqueue((sitemap, 0));
        }

        while (pending.Count > 0 &&
               fetched < _options.MaxSitemapsPerOrigin &&
               urls.Count < _options.MaxUrlsPerOrigin)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (sitemapUri, indexDepth) = pending.Dequeue();

            if (!robotsPolicy.IsAllowed(sitemapUri, userAgent))
            {
                rejected++;
                continue;
            }

            var fetch = await httpClient.FetchResourceAsync(
                sitemapUri.AbsoluteUri,
                _options.MaxResponseBytes,
                cancellationToken,
                uri => IsSameOrigin(origin, uri) && robotsPolicy.IsAllowed(uri, userAgent));
            if (!fetch.Success || fetch.Content is null)
            {
                errors.Add($"{sitemapUri.AbsoluteUri}: {fetch.ErrorCode ?? "SITEMAP_FETCH_FAILED"}");
                continue;
            }

            if (fetch.FinalUri is null || !IsSameOrigin(origin, fetch.FinalUri))
            {
                rejected++;
                errors.Add($"{sitemapUri.AbsoluteUri}: CROSS_ORIGIN_SITEMAP_REDIRECT");
                continue;
            }

            if (fetch.ContentType is not null &&
                fetch.ContentType.Equals("text/html", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"{sitemapUri.AbsoluteUri}: UNSUPPORTED_SITEMAP_CONTENT_TYPE");
                continue;
            }

            SitemapDocument document;
            try
            {
                document = parser.Parse(Encoding.UTF8.GetString(fetch.Content),
                    Math.Min(SitemapXmlParser.MaximumEntriesPerDocument, _options.MaxUrlsPerOrigin));
            }
            catch (Exception exception) when (exception is System.Xml.XmlException or InvalidOperationException)
            {
                errors.Add($"{sitemapUri.AbsoluteUri}: MALFORMED_SITEMAP");
                continue;
            }

            fetched++;
            if (document.WasTruncated)
                errors.Add($"{sitemapUri.AbsoluteUri}: SITEMAP_ENTRY_LIMIT_REACHED");

            foreach (var location in document.Locations)
            {
                if (!IsSameOrigin(origin, location) || !robotsPolicy.IsAllowed(location, userAgent))
                {
                    rejected++;
                    continue;
                }

                if (document.Kind == SitemapDocumentKind.Index)
                {
                    if (indexDepth >= _options.MaxIndexDepth ||
                        visited.Count >= _options.MaxSitemapsPerOrigin)
                    {
                        rejected++;
                        continue;
                    }

                    if (visited.Add(Normalize(location)))
                        pending.Enqueue((location, indexDepth + 1));
                    continue;
                }

                var normalized = Normalize(location);
                if (urls.Count < _options.MaxUrlsPerOrigin)
                    urls.TryAdd(normalized, new SitemapUrlEntry(location, sitemapUri));
            }
        }

        if (pending.Count > 0)
            errors.Add("SITEMAP_DOCUMENT_LIMIT_REACHED");

        return new SitemapDiscoveryResult(urls.Values.ToArray(), fetched, rejected, errors);
    }

    private static Uri GetOrigin(Uri uri) =>
        new UriBuilder(uri.Scheme, uri.Host, uri.Port) { Path = "/", Query = "", Fragment = "" }.Uri;

    private static bool IsSameOrigin(Uri left, Uri right) =>
        string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.IdnHost, right.IdnHost, StringComparison.OrdinalIgnoreCase) &&
        left.Port == right.Port;

    private static string Normalize(Uri uri)
    {
        var builder = new UriBuilder(uri) { Fragment = string.Empty };
        if ((builder.Scheme == Uri.UriSchemeHttp && builder.Port == 80) ||
            (builder.Scheme == Uri.UriSchemeHttps && builder.Port == 443))
            builder.Port = -1;
        return builder.Uri.AbsoluteUri;
    }

    private sealed record CacheEntry(SitemapDiscoveryResult Result, DateTimeOffset ExpiresAt);
}
