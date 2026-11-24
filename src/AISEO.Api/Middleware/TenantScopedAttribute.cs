namespace AISEO.Api.Middleware;

/// <summary>
/// Marks an endpoint as requiring a validated tenant context and SQL Server
/// SESSION_CONTEXT before it accesses tenant-owned data.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true)]
public sealed class TenantScopedAttribute : Attribute
{
}
