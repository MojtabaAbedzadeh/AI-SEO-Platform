namespace AISEO.Infrastructure.Persistence;

/// <summary>Request-scoped tenant selection. Must be set only after membership validation.</summary>
public sealed class TenantContext
{
    public Guid? TenantId { get; private set; }

    public void Set(Guid tenantId) => TenantId = tenantId;
    public void Clear() => TenantId = null;
}
