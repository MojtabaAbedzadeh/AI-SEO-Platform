using System.Security.Claims;
using AISEO.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AISEO.Api.Middleware;

public sealed class TenantResolutionMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(
        HttpContext context,
        AppDbContext db,
        TenantContext tenantContext)
    {
        if (context.Request.Path.StartsWithSegments("/health") ||
            context.Request.Path.StartsWithSegments("/openapi"))
        {
            await next(context);
            return;
        }

        if (context.User.Identity?.IsAuthenticated != true)
        {
            await next(context);
            return;
        }

        var rawTenantId = context.Request.Headers["X-Tenant-ID"].FirstOrDefault();
        if (!Guid.TryParse(rawTenantId, out var tenantId))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new
            {
                error = new { code = "TENANT_REQUIRED", message = "A valid X-Tenant-ID header is required." }
            });
            return;
        }

        var rawUserId = context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                        ?? context.User.FindFirstValue("sub");

        if (!Guid.TryParse(rawUserId, out var userId))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var hasMembership = await db.TenantMemberships
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId &&
                           x.UserId == userId &&
                           x.Status == "active",
                context.RequestAborted);

        if (!hasMembership)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new
            {
                error = new { code = "TENANT_FORBIDDEN", message = "No active membership for selected tenant." }
            });
            return;
        }

        var tenantIsActive = await db.Tenants
            .AsNoTracking()
            .AnyAsync(x => x.Id == tenantId && x.Status == "active",
                context.RequestAborted);

        if (!tenantIsActive)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        tenantContext.Set(tenantId);
        await using var transaction =
            await db.Database.BeginTransactionAsync(context.RequestAborted);

        var sessionContextWasSet = false;
        try
        {
            await DatabaseTenantSecurity.SetTenantAsync(db, tenantId, context.RequestAborted);
            sessionContextWasSet = true;

            await next(context);

            await DatabaseTenantSecurity.ClearTenantAsync(db, CancellationToken.None);
            sessionContextWasSet = false;

            if (context.Response.StatusCode < 400)
                await transaction.CommitAsync(context.RequestAborted);
            else
                await transaction.RollbackAsync(context.RequestAborted);
        }
        catch
        {
            if (sessionContextWasSet)
            {
                try
                {
                    await DatabaseTenantSecurity.ClearTenantAsync(db, CancellationToken.None);
                }
                catch
                {
                    // The connection is disposed with the request-scoped DbContext.
                    // Keep the original exception; pool reset is an additional safeguard.
                }
            }

            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch
            {
                // Preserve the original request exception.
            }

            throw;
        }
        finally
        {
            tenantContext.Clear();
        }
    }
}
