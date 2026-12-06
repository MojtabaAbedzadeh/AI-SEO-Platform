using System.Collections.Concurrent;
using System.Text;
using AISEO.Crawler.Http;

namespace AISEO.Crawler.Robots;

/// <summary>
/// Retrieves and caches robots.txt once per origin. A missing file (404/410)
/// allows crawling; access-denied, server, transport and malformed-only
/// responses fail closed to avoid crawling without a usable policy.
/// </summary>
public sealed class RobotsTxtService(
    SafeCrawlerHttpClient httpClient,
    RobotsTxtParser parser)
{
    public const int MaximumRobotsBytes = 512 * 1024;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FailureCacheDuration = TimeSpan.FromMinutes(2);

    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);

    public async Task<RobotsPolicy> GetPolicyAsync(Uri pageUri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pageUri);
        if (!pageUri.IsAbsoluteUri ||
            (pageUri.Scheme != Uri.UriSchemeHttp && pageUri.Scheme != Uri.UriSchemeHttps))
            return RobotsPolicy.DisallowAll("invalid_origin");

        var origin = GetOrigin(pageUri);
        var key = origin.GetLeftPart(UriPartial.Authority);
        if (_cache.TryGetValue(key, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
            return cached.Policy;

        var gate = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_cache.TryGetValue(key, out cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
                return cached.Policy;

            var robotsUri = new Uri(origin, "/robots.txt");
            RobotsPolicy policy;
            try
            {
                var fetch = await httpClient.FetchResourceAsync(
                    robotsUri.AbsoluteUri, MaximumRobotsBytes, cancellationToken);

                if (fetch.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone)
                {
                    policy = RobotsPolicy.AllowAll("unavailable");
                }
                else if (!fetch.Success || fetch.Content is null)
                {
                    policy = RobotsPolicy.DisallowAll(
                        fetch.StatusCode is null ? "unreachable" : "unavailable_error");
                }
                else if (fetch.ContentType is not null &&
                         !fetch.ContentType.Equals("text/plain", StringComparison.OrdinalIgnoreCase))
                {
                    policy = RobotsPolicy.DisallowAll("malformed");
                }
                else
                {
                    var text = Encoding.UTF8.GetString(fetch.Content);
                    policy = parser.Parse(text);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                policy = RobotsPolicy.DisallowAll("unreachable");
            }

            var duration = policy.Status is "available" or "unavailable"
                ? CacheDuration
                : FailureCacheDuration;
            _cache[key] = new CacheEntry(policy, DateTimeOffset.UtcNow.Add(duration));
            return policy;
        }
        finally
        {
            gate.Release();
        }
    }

    private static Uri GetOrigin(Uri uri) =>
        new UriBuilder(uri.Scheme, uri.Host, uri.Port) { Path = "/", Query = "", Fragment = "" }.Uri;

    private sealed record CacheEntry(RobotsPolicy Policy, DateTimeOffset ExpiresAt);
}
