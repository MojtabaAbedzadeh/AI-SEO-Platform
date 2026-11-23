namespace AISEO.Domain.Entities;
public sealed class Tenant
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ParentTenantId { get; set; }
    public string TenantType { get; set; } = "customer";
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string Status { get; set; } = "active";
    public string Locale { get; set; } = "fa-IR";
    public string TimeZone { get; set; } = "Asia/Tehran";
    public string SettingsJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
