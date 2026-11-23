namespace AISEO.Domain.Entities;
public sealed class Site
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string CanonicalUrl { get; set; } = string.Empty;
    public string NormalizedDomain { get; set; } = string.Empty;
    public string CmsType { get; set; } = "wordpress";
    public string Status { get; set; } = "pending";
    public string SettingsJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
