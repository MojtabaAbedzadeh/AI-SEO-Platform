using System.Data;
using System.Data.Common;
using AISEO.Api.Middleware;
using AISEO.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AISEO.Api.Controllers;

[ApiController]
[Authorize]
[TenantScoped]
[Route("api/v1/sites/{siteId:guid}/crawls")]
public sealed class CrawlRunsController(
    AppDbContext db,
    TenantContext tenantContext) : ControllerBase
{
    public sealed record CrawlRunListItem(
        Guid Id,
        string Status,
        DateTimeOffset CreatedAt,
        DateTimeOffset? StartedAt,
        DateTimeOffset? CompletedAt,
        long TotalPages,
        long ProcessedPages,
        long SuccessfulPages,
        long FailedPages,
        decimal? AverageSeoScore);

    [HttpGet]
    public async Task<IActionResult> List(
        Guid siteId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (page < 1)
            return BadRequest(new { error = new { code = "PAGE_INVALID", message = "Page must be greater than zero." } });

        if (pageSize is < 1 or > 50)
            return BadRequest(new { error = new { code = "PAGE_SIZE_INVALID", message = "Page size must be between 1 and 50." } });

        var tenantId = tenantContext.TenantId
            ?? throw new InvalidOperationException("Tenant context is missing.");

        var siteExists = await db.Sites.AsNoTracking()
            .AnyAsync(site => site.Id == siteId && site.Status != "archived", cancellationToken);

        if (!siteExists)
            return NotFound(new { error = new { code = "SITE_NOT_FOUND", message = "The requested site was not found." } });

        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            throw new InvalidOperationException("Tenant-scoped SQL connection is not open.");

        long totalCount;
        await using (var countCommand = connection.CreateCommand())
        {
            countCommand.CommandText = """
                SELECT COUNT_BIG(*)
                FROM dbo.crawl_runs
                WHERE tenant_id = @tenantId AND site_id = @siteId;
                """;
            AddParameter(countCommand, "@tenantId", tenantId, DbType.Guid);
            AddParameter(countCommand, "@siteId", siteId, DbType.Guid);
            totalCount = Convert.ToInt64(await countCommand.ExecuteScalarAsync(cancellationToken));
        }

        var offset = ((long)page - 1L) * pageSize;
        var items = new List<CrawlRunListItem>();

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT
                    run.id,
                    run.status,
                    run.created_at,
                    run.started_at,
                    run.completed_at,
                    COUNT_BIG(queue.id) AS total_pages,
                    COALESCE(SUM(CASE WHEN queue.status IN (N'completed', N'failed') THEN CONVERT(bigint, 1) ELSE CONVERT(bigint, 0) END), 0) AS processed_pages,
                    COALESCE(SUM(CASE WHEN queue.status = N'completed' THEN CONVERT(bigint, 1) ELSE CONVERT(bigint, 0) END), 0) AS successful_pages,
                    COALESCE(SUM(CASE WHEN queue.status = N'failed' THEN CONVERT(bigint, 1) ELSE CONVERT(bigint, 0) END), 0) AS failed_pages,
                    AVG(CASE WHEN queue.status = N'completed' THEN page.seo_score END) AS average_seo_score
                FROM dbo.crawl_runs AS run
                LEFT JOIN dbo.crawl_queue AS queue
                    ON queue.tenant_id = run.tenant_id
                   AND queue.site_id = run.site_id
                   AND queue.crawl_run_id = run.id
                LEFT JOIN dbo.crawl_page_results AS page
                    ON page.tenant_id = queue.tenant_id
                   AND page.site_id = queue.site_id
                   AND page.crawl_queue_id = queue.id
                WHERE run.tenant_id = @tenantId
                  AND run.site_id = @siteId
                GROUP BY run.id, run.status, run.created_at, run.started_at, run.completed_at
                ORDER BY run.created_at DESC, run.id DESC
                OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY;
                """;

            AddParameter(command, "@tenantId", tenantId, DbType.Guid);
            AddParameter(command, "@siteId", siteId, DbType.Guid);
            AddParameter(command, "@offset", offset, DbType.Int64);
            AddParameter(command, "@pageSize", pageSize, DbType.Int32);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                items.Add(new CrawlRunListItem(
                    reader.GetGuid(0),
                    reader.GetString(1),
                    reader.GetFieldValue<DateTimeOffset>(2),
                    reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3),
                    reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
                    reader.GetInt64(5),
                    reader.GetInt64(6),
                    reader.GetInt64(7),
                    reader.GetInt64(8),
                    reader.IsDBNull(9) ? null : reader.GetDecimal(9)));
            }
        }

        return Ok(new
        {
            data = new
            {
                siteId,
                page,
                pageSize,
                totalCount,
                totalPages = totalCount == 0 ? 0L : (long)Math.Ceiling(totalCount / (double)pageSize),
                items
            }
        });
    }

    private static void AddParameter(
        DbCommand command,
        string name,
        object value,
        DbType type)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
