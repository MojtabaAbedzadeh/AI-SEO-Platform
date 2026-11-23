using Microsoft.EntityFrameworkCore;

namespace AISEO.Infrastructure.Persistence;

/// <summary>
/// Sets SQL Server SESSION_CONTEXT for Row-Level Security predicates.
/// The value must be cleared before the connection is returned to the pool.
/// </summary>
public static class DatabaseTenantSecurity
{
    public static Task SetTenantAsync(
        AppDbContext db,
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"EXEC sys.sp_set_session_context @key=N'tenant_id', @value={tenantId}",
            cancellationToken);
    }

    public static Task ClearTenantAsync(
        AppDbContext db,
        CancellationToken cancellationToken = default)
    {
        return db.Database.ExecuteSqlRawAsync(
            "EXEC sys.sp_set_session_context @key=N'tenant_id', @value=NULL;",
            cancellationToken);
    }
}
