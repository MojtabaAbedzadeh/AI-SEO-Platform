namespace AISEO.Domain.Entities;
public sealed class License
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public Guid? SiteId { get; set; }
    public string KeyHash { get; set; } = string.Empty;
    public string Status { get; set; } = "pending";
    public int MaxSites { get; set; } = 1;
    public DateTimeOffset StartsAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
