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
[Route("api/v1/sites/{siteId:guid}/issues")]
public sealed class CrawlIssuesController(
    AppDbContext db,
    TenantContext tenantContext) : ControllerBase
{
    public sealed record IssueOccurrenceListItem(
        Guid PageResultId,
        string RequestedUrl,
        string FinalUrl,
        string Title,
        DateTimeOffset CrawledAt,
        string Code,
        int Category,
        int Severity,
        string Message,
        string Recommendation,
        string? Evidence);

    public sealed record IssueOccurrenceSummary(
        long IssueOccurrences,
        long DistinctIssueTypes,
        long AffectedPages);

    [HttpGet]
    public async Task<IActionResult> List(
        Guid siteId,
        [FromQuery] Guid? crawlRunId = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] int? severity = null,
        [FromQuery] int? category = null,
        [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
    {
        if (page < 1)
            return BadRequest(new { error = new { code = "PAGE_INVALID", message = "Page must be greater than zero." } });

        if (pageSize is < 1 or > 100)
            return BadRequest(new { error = new { code = "PAGE_SIZE_INVALID", message = "Page size must be between 1 and 100." } });

        if (severity is < 0 or > 4)
            return BadRequest(new { error = new { code = "ISSUE_SEVERITY_INVALID", message = "Severity must be between 0 and 4." } });

        if (category is < 0 or > 5)
            return BadRequest(new { error = new { code = "ISSUE_CATEGORY_INVALID", message = "Category must be between 0 and 5." } });

        if (search is { Length: > 120 })
            return BadRequest(new { error = new { code = "ISSUE_SEARCH_TOO_LONG", message = "Search text must not exceed 120 characters." } });

        var normalizedSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var tenantId = tenantContext.TenantId
            ?? throw new InvalidOperationException("Tenant context is missing.");

        var siteExists = await db.Sites.AsNoTracking()
            .AnyAsync(site => site.Id == siteId && site.Status != "archived", cancellationToken);

        if (!siteExists)
            return NotFound(new { error = new { code = "SITE_NOT_FOUND", message = "The requested site was not found." } });

        Guid? effectiveRunId = crawlRunId;
        if (effectiveRunId.HasValue)
        {
            var runExists = await db.CrawlRuns.AsNoTracking()
                .AnyAsync(run => run.Id == effectiveRunId.Value && run.SiteId == siteId, cancellationToken);

            if (!runExists)
                return NotFound(new { error = new { code = "CRAWL_RUN_NOT_FOUND", message = "The requested crawl run was not found for this site." } });
        }
        else
        {
            effectiveRunId = await db.CrawlRuns.AsNoTracking()
                .Where(run => run.SiteId == siteId)
                .OrderByDescending(run => run.CreatedAt)
                .ThenByDescending(run => run.Id)
                .Select(run => (Guid?)run.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (!effectiveRunId.HasValue)
        {
            return Ok(new
            {
                data = new
                {
                    siteId,
                    crawlRunId = (Guid?)null,
                    page,
                    pageSize,
                    totalCount = 0L,
                    totalPages = 0L,
                    summary = new IssueOccurrenceSummary(0, 0, 0),
                    items = Array.Empty<IssueOccurrenceListItem>()
                }
            });
        }

        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            throw new InvalidOperationException("Tenant-scoped SQL connection is not open.");

        const string issueOccurrencesCte = """
            WITH issue_occurrences AS
            (
                SELECT
                    result.id AS page_result_id,
                    result.requested_url,
                    result.final_url,
                    result.title,
                    result.crawled_at,
                    issue.code,
                    COALESCE(issue.category, 0) AS category,
                    COALESCE(issue.severity, 0) AS severity,
                    COALESCE(issue.message, N'') AS message,
                    COALESCE(issue.recommendation, N'') AS recommendation,
                    issue.evidence
                FROM dbo.crawl_page_results AS result
                INNER JOIN dbo.crawl_queue AS queue
                    ON queue.id = result.crawl_queue_id
                   AND queue.tenant_id = result.tenant_id
                   AND queue.site_id = result.site_id
                CROSS APPLY OPENJSON(result.seo_score_json, '$.issues')
                WITH
                (
                    code nvarchar(120) '$.code',
                    category int '$.category',
                    severity int '$.severity',
                    message nvarchar(1000) '$.message',
                    recommendation nvarchar(2000) '$.recommendation',
                    evidence nvarchar(2000) '$.evidence'
                ) AS issue
                WHERE result.tenant_id = @tenantId
                  AND result.site_id = @siteId
                  AND queue.crawl_run_id = @crawlRunId
                  AND NULLIF(issue.code, N'') IS NOT NULL
            )
            """;

        long totalCount;
        IssueOccurrenceSummary summary;

        await using (var summaryCommand = connection.CreateCommand())
        {
            summaryCommand.CommandText = issueOccurrencesCte + """
                SELECT
                    COUNT_BIG(*) AS issue_occurrences,
                    COUNT_BIG(DISTINCT code) AS distinct_issue_types,
                    COUNT_BIG(DISTINCT page_result_id) AS affected_pages
                FROM issue_occurrences
                WHERE (@severity IS NULL OR severity = @severity)
                  AND (@category IS NULL OR category = @category)
                  AND
                  (
                      @search IS NULL
                      OR CHARINDEX(@search, code) > 0
                      OR CHARINDEX(@search, message) > 0
                      OR CHARINDEX(@search, recommendation) > 0
                      OR CHARINDEX(@search, requested_url) > 0
                      OR CHARINDEX(@search, final_url) > 0
                      OR CHARINDEX(@search, title) > 0
                  );
                """;

            AddCommonParameters(summaryCommand, tenantId, siteId, effectiveRunId.Value, severity, category, normalizedSearch);

            await using var reader = await summaryCommand.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("The issue inventory summary could not be read.");

            totalCount = reader.GetInt64(0);
            summary = new IssueOccurrenceSummary(
                totalCount,
                reader.GetInt64(1),
                reader.GetInt64(2));
        }

        var offset = ((long)page - 1L) * pageSize;
        var items = new List<IssueOccurrenceListItem>();

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = issueOccurrencesCte + """
                SELECT
                    page_result_id,
                    requested_url,
                    final_url,
                    title,
                    crawled_at,
                    code,
                    category,
                    severity,
                    message,
                    recommendation,
                    evidence
                FROM issue_occurrences
                WHERE (@severity IS NULL OR severity = @severity)
                  AND (@category IS NULL OR category = @category)
                  AND
                  (
                      @search IS NULL
                      OR CHARINDEX(@search, code) > 0
                      OR CHARINDEX(@search, message) > 0
                      OR CHARINDEX(@search, recommendation) > 0
                      OR CHARINDEX(@search, requested_url) > 0
                      OR CHARINDEX(@search, final_url) > 0
                      OR CHARINDEX(@search, title) > 0
                  )
                ORDER BY severity DESC, category, code, title, requested_url, page_result_id
                OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY;
                """;

            AddCommonParameters(command, tenantId, siteId, effectiveRunId.Value, severity, category, normalizedSearch);
            AddParameter(command, "@offset", offset, DbType.Int64);
            AddParameter(command, "@pageSize", pageSize, DbType.Int32);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                items.Add(new IssueOccurrenceListItem(
                    reader.GetGuid(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetFieldValue<DateTimeOffset>(4),
                    reader.GetString(5),
                    reader.GetInt32(6),
                    reader.GetInt32(7),
                    reader.GetString(8),
                    reader.GetString(9),
                    reader.IsDBNull(10) ? null : reader.GetString(10)));
            }
        }

        return Ok(new
        {
            data = new
            {
                siteId,
                crawlRunId = effectiveRunId,
                page,
                pageSize,
                totalCount,
                totalPages = totalCount == 0 ? 0L : (long)Math.Ceiling(totalCount / (double)pageSize),
                summary,
                items
            }
        });
    }

    private static void AddCommonParameters(
        DbCommand command,
        Guid tenantId,
        Guid siteId,
        Guid crawlRunId,
        int? severity,
        int? category,
        string? search)
    {
        AddParameter(command, "@tenantId", tenantId, DbType.Guid);
        AddParameter(command, "@siteId", siteId, DbType.Guid);
        AddParameter(command, "@crawlRunId", crawlRunId, DbType.Guid);
        AddParameter(command, "@severity", severity.HasValue ? severity.Value : DBNull.Value, DbType.Int32);
        AddParameter(command, "@category", category.HasValue ? category.Value : DBNull.Value, DbType.Int32);
        AddParameter(command, "@search", search is null ? DBNull.Value : search, DbType.String);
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
