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
        // Only endpoints explicitly marked as tenant-scoped require tenant selection.
        // This keeps platform-level endpoints (health, authentication, central admin)
        // independent from a customer tenant while making tenant scope opt-in and reviewable.
        var isTenantScoped =
            context.GetEndpoint()?.Metadata.GetMetadata<TenantScopedAttribute>() is not null;

        if (!isTenantScoped)
        {
            await next(context);
            return;
        }

        if (context.User.Identity?.IsAuthenticated != true)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var rawTenantId = context.Request.Headers["X-Tenant-ID"].FirstOrDefault();
        if (!Guid.TryParse(rawTenantId, out var tenantId))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new
            {
                error = new
                {
                    code = "TENANT_REQUIRED",
                    message = "A valid X-Tenant-ID header is required."
                }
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

        // Membership and tenant status are checked before SESSION_CONTEXT is set.
        // These are control-plane lookups; tenant-owned data access starts below.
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
                error = new
                {
                    code = "TENANT_FORBIDDEN",
                    message = "No active membership for selected tenant."
                }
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

        await using var transaction =
            await db.Database.BeginTransactionAsync(context.RequestAborted);

        var sessionContextWasSet = false;
        tenantContext.Set(tenantId);

        try
        {
            // Mark cleanup as required before sending the command: a network or
            // cancellation failure can occur after SQL Server applied the value.
            sessionContextWasSet = true;
            await DatabaseTenantSecurity.SetTenantAsync(
                db, tenantId, context.RequestAborted);

            await next(context);

            // Clear the connection-scoped value before the connection can return
            // to the pool. Do not use the request token for security cleanup.
            await DatabaseTenantSecurity.ClearTenantAsync(db, CancellationToken.None);
            sessionContextWasSet = false;

            if (context.Response.StatusCode < StatusCodes.Status400BadRequest)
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
                    await DatabaseTenantSecurity.ClearTenantAsync(
                        db, CancellationToken.None);
                }
                catch
                {
                    // Preserve the original exception. The request-scoped DbContext
                    // and connection are disposed after this middleware completes.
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
