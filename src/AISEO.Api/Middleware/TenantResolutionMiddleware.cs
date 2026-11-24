using System.Runtime.ExceptionServices;
using System.Security.Claims;
using AISEO.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AISEO.Api.Middleware;

public sealed class TenantResolutionMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(
        HttpContext context,
        AppDbContext db,
        TenantContext tenantContext)
    {
        // Only explicitly marked endpoints require a validated tenant context.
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

        // Validate the user, membership and tenant before establishing SQL tenant scope.
        // This query intentionally uses only control-plane tables.
        var hasAccess = await (
            from membership in db.TenantMemberships.AsNoTracking()
            join user in db.Users.AsNoTracking()
                on membership.UserId equals user.Id
            join tenant in db.Tenants.AsNoTracking()
                on membership.TenantId equals tenant.Id
            where membership.TenantId == tenantId
                  && membership.UserId == userId
                  && membership.Status == "active"
                  && user.Status == "active"
                  && tenant.Status == "active"
            select membership.Id
        ).AnyAsync(context.RequestAborted);

        if (!hasAccess)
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

        var connectionOpened = false;
        var sessionContextMayBeSet = false;
        Exception? requestException = null;

        try
        {
            // Pin this DbContext to one physical SQL connection for the complete
            // tenant-scoped request. This avoids a request-wide database transaction.
            await db.Database.OpenConnectionAsync(context.RequestAborted);
            connectionOpened = true;

            tenantContext.Set(tenantId);

            // Set the cleanup flag before executing the command because cancellation
            // or a network failure can occur after SQL Server applies the value.
            sessionContextMayBeSet = true;
            await DatabaseTenantSecurity.SetTenantAsync(
                db,
                tenantId,
                context.RequestAborted);

            await next(context);
        }
        catch (Exception ex)
        {
            requestException = ex;
            throw;
        }
        finally
        {
            tenantContext.Clear();

            Exception? cleanupException = null;

            if (connectionOpened && sessionContextMayBeSet)
            {
                try
                {
                    // Security cleanup must run even if the request was cancelled.
                    await DatabaseTenantSecurity.ClearTenantAsync(
                        db,
                        CancellationToken.None);

                    sessionContextMayBeSet = false;
                }
                catch (Exception ex)
                {
                    cleanupException = ex;

                    // Do not return a connection with an unknown SESSION_CONTEXT
                    // to the pool. ClearPool marks its pooled connections for disposal.
                    try
                    {
                        if (db.Database.GetDbConnection() is SqlConnection sqlConnection)
                        {
                            SqlConnection.ClearPool(sqlConnection);
                        }
                    }
                    catch (Exception poolException)
                    {
                        cleanupException = new AggregateException(
                            "Failed to clear SQL SESSION_CONTEXT and its connection pool.",
                            ex,
                            poolException);
                    }
                }
            }

            if (connectionOpened)
            {
                try
                {
                    await db.Database.CloseConnectionAsync();
                }
                catch (Exception closeException)
                {
                    cleanupException ??= closeException;
                }
            }

            // Preserve the original endpoint exception. If the request itself
            // succeeded, surface a cleanup failure instead of silently continuing.
            if (requestException is null && cleanupException is not null)
            {
                ExceptionDispatchInfo.Capture(cleanupException).Throw();
            }
        }
    }
}
