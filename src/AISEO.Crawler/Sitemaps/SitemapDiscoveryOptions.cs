namespace AISEO.Crawler.Sitemaps;

public sealed record SitemapDiscoveryOptions
{
    public int MaxResponseBytes { get; init; } = 2 * 1024 * 1024;
    public int MaxSitemapsPerOrigin { get; init; } = 10;
    public int MaxUrlsPerOrigin { get; init; } = 10_000;
    public int MaxIndexDepth { get; init; } = 5;
    public int CacheMinutes { get; init; } = 20;

    public void Validate()
    {
        if (MaxResponseBytes is < 1 or > 10 * 1024 * 1024)
            throw new InvalidOperationException("SitemapDiscovery:MaxResponseBytes must be between 1 byte and 10 MiB.");
        if (MaxSitemapsPerOrigin is < 1 or > 50)
            throw new InvalidOperationException("SitemapDiscovery:MaxSitemapsPerOrigin must be between 1 and 50.");
        if (MaxUrlsPerOrigin is < 1 or > 50_000)
            throw new InvalidOperationException("SitemapDiscovery:MaxUrlsPerOrigin must be between 1 and 50000.");
        if (MaxIndexDepth is < 0 or > 5)
            throw new InvalidOperationException("SitemapDiscovery:MaxIndexDepth must be between 0 and 5.");
        if (CacheMinutes is < 1 or > 1440)
            throw new InvalidOperationException("SitemapDiscovery:CacheMinutes must be between 1 and 1440.");
    }
}
