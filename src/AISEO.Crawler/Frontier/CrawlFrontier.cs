namespace AISEO.Crawler.Frontier;

public sealed record CrawlFrontierOptions
{
    public int MaxPages { get; init; } = 500;
    public int MaxDepth { get; init; } = 5;
    public bool IncludeNofollowLinks { get; init; }
}

public sealed record CrawlQueueItem(
    Uri Url,
    Uri? DiscoveredFrom,
    int Depth,
    long Sequence);

public sealed record CrawlFrontierSnapshot(
    int DiscoveredCount,
    int PendingCount,
    int DequeuedCount,
    int RejectedCount,
    bool IsAtCapacity);

/// <summary>
/// A bounded, in-memory URL frontier for a single-origin crawl.
/// Persistence, robots.txt policy and distributed coordination are intentionally
/// handled by later layers; this class only owns deterministic URL admission and ordering.
/// </summary>
public sealed class CrawlFrontier
{
    private readonly object _sync = new();
    private readonly Uri _origin;
    private readonly CrawlFrontierOptions _options;
    private readonly PriorityQueue<CrawlQueueItem, (int Depth, long Sequence)> _pending = new();
    private readonly HashSet<string> _discovered = new(StringComparer.OrdinalIgnoreCase);
    private long _sequence;
    private int _dequeuedCount;
    private int _rejectedCount;

    public CrawlFrontier(Uri startUrl, CrawlFrontierOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(startUrl);
        _options = options ?? new CrawlFrontierOptions();

        if (_options.MaxPages is < 1 or > 100_000)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxPages must be between 1 and 100000.");
        if (_options.MaxDepth is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxDepth must be between 0 and 100.");

        if (!IsHttpUrl(startUrl) || !string.IsNullOrEmpty(startUrl.UserInfo))
            throw new ArgumentException("The start URL must be an absolute HTTP(S) URL without embedded credentials.", nameof(startUrl));

        _origin = startUrl;
        TryEnqueue(startUrl, null, 0);
    }

    public Uri Origin => _origin;

    public bool TryDequeue(out CrawlQueueItem? item)
    {
        lock (_sync)
        {
            if (!_pending.TryDequeue(out item, out _))
                return false;

            _dequeuedCount++;
            return true;
        }
    }

    public int EnqueueDiscovered(Uri sourcePage, IEnumerable<Parsing.SeoLink> links, int sourceDepth)
    {
        ArgumentNullException.ThrowIfNull(sourcePage);
        ArgumentNullException.ThrowIfNull(links);

        if (!IsSameOrigin(_origin, sourcePage) || sourceDepth < 0)
        {
            lock (_sync) _rejectedCount++;
            return 0;
        }

        var added = 0;
        foreach (var link in links)
        {
            if (link is null || (!link.IsInternal) || (link.IsNoFollow && !_options.IncludeNofollowLinks))
            {
                lock (_sync) _rejectedCount++;
                continue;
            }

            if (!Uri.TryCreate(link.Url, UriKind.Absolute, out var target) ||
                !TryEnqueue(target, sourcePage, sourceDepth + 1))
                continue;

            added++;
        }

        return added;
    }

    public CrawlFrontierSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            return new CrawlFrontierSnapshot(
                _discovered.Count,
                _pending.Count,
                _dequeuedCount,
                _rejectedCount,
                _discovered.Count >= _options.MaxPages);
        }
    }

    private bool TryEnqueue(Uri candidate, Uri? source, int depth)
    {
        lock (_sync)
        {
            if (!IsHttpUrl(candidate) ||
                !string.IsNullOrEmpty(candidate.UserInfo) ||
                !IsSameOrigin(_origin, candidate) ||
                depth > _options.MaxDepth)
            {
                _rejectedCount++;
                return false;
            }

            var normalized = Normalize(candidate);
            if (!_discovered.Add(normalized))
            {
                _rejectedCount++;
                return false;
            }

            if (_discovered.Count > _options.MaxPages)
            {
                _discovered.Remove(normalized);
                _rejectedCount++;
                return false;
            }

            var canonicalUri = new Uri(normalized, UriKind.Absolute);
            var sequence = _sequence++;
            var item = new CrawlQueueItem(canonicalUri, source, depth, sequence);
            _pending.Enqueue(item, (depth, sequence));
            return true;
        }
    }

    private static bool IsHttpUrl(Uri uri) =>
        uri.IsAbsoluteUri &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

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
}
