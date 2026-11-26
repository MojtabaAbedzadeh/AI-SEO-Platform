namespace AISEO.Domain.Entities;

/// <summary>
/// A single, immutable crawl execution for one tenant-owned site.
/// Queue items and page results are scoped to this run.
/// </summary>
public sealed class CrawlRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public Guid SiteId { get; set; }
    public string Status { get; set; } = "queued";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
