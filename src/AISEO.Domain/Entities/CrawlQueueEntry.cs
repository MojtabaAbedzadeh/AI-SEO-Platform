namespace AISEO.Domain.Entities;

/// <summary>
/// Durable, tenant-owned work item for the crawl pipeline.
/// The row is the source of truth for retries and worker leases.
/// </summary>
public sealed class CrawlQueueEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public Guid SiteId { get; set; }
    public Guid CrawlRunId { get; set; }
    public string Url { get; set; } = string.Empty;
    public string NormalizedUrl { get; set; } = string.Empty;
    public string? DiscoveredFromUrl { get; set; }
    public string DiscoverySource { get; set; } = "seed";
    public int Depth { get; set; }
    public string Status { get; set; } = "pending";
    public int AttemptCount { get; set; }
    public DateTimeOffset AvailableAt { get; set; } = DateTimeOffset.UtcNow;
    public string? LeaseToken { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public string? LastErrorCode { get; set; }
    public string? LastErrorMessage { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
