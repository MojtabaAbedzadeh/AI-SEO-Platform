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
        decimal? AverageSeoScore,
        decimal? AverageCoveragePercent);

    public sealed record CrawlRunComparisonPage(
        string NormalizedUrl,
        string? FromUrl,
        string? ToUrl,
        string? FromTitle,
        string? ToTitle,
        decimal? FromSeoScore,
        decimal? ToSeoScore,
        decimal? ScoreDelta,
        string ChangeType);

    public sealed record CrawlRunIssueComparison(
        string Code,
        int Category,
        int Severity,
        string Message,
        string Recommendation,
        string? Evidence,
        long FromAffectedPages,
        long ToAffectedPages,
        long AddedPageOccurrences,
        long ResolvedPageOccurrences,
        long AffectedPagesDelta,
        string ChangeType);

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
                    AVG(CASE WHEN queue.status = N'completed' THEN page.seo_score END) AS average_seo_score,
                    AVG(CASE WHEN queue.status = N'completed' THEN CONVERT(decimal(9, 2), page.seo_coverage_percent) END) AS average_coverage_percent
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
                    reader.IsDBNull(9) ? null : reader.GetDecimal(9),
                    reader.IsDBNull(10) ? null : reader.GetDecimal(10)));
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

    [HttpGet("compare")]
    public async Task<IActionResult> Compare(
        Guid siteId,
        [FromQuery] Guid fromRunId,
        [FromQuery] Guid toRunId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (fromRunId == Guid.Empty || toRunId == Guid.Empty || fromRunId == toRunId)
            return BadRequest(new { error = new { code = "CRAWL_RUN_COMPARISON_INVALID", message = "Choose two different crawl runs to compare." } });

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

        var matchingRunCount = await db.CrawlRuns.AsNoTracking()
            .CountAsync(run =>
                run.SiteId == siteId &&
                (run.Id == fromRunId || run.Id == toRunId),
                cancellationToken);

        if (matchingRunCount != 2)
            return NotFound(new { error = new { code = "CRAWL_RUN_NOT_FOUND", message = "One or both crawl runs were not found for this site." } });

        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            throw new InvalidOperationException("Tenant-scoped SQL connection is not open.");

        const string pairedPagesCte = """
            WITH from_pages AS
            (
                SELECT
                    queue.normalized_url,
                    result.requested_url,
                    result.title,
                    result.seo_score,
                    result.seo_coverage_percent
                FROM dbo.crawl_queue AS queue
                INNER JOIN dbo.crawl_page_results AS result
                    ON result.tenant_id = queue.tenant_id
                   AND result.site_id = queue.site_id
                   AND result.crawl_queue_id = queue.id
                WHERE queue.tenant_id = @tenantId
                  AND queue.site_id = @siteId
                  AND queue.crawl_run_id = @fromRunId
            ),
            to_pages AS
            (
                SELECT
                    queue.normalized_url,
                    result.requested_url,
                    result.title,
                    result.seo_score,
                    result.seo_coverage_percent
                FROM dbo.crawl_queue AS queue
                INNER JOIN dbo.crawl_page_results AS result
                    ON result.tenant_id = queue.tenant_id
                   AND result.site_id = queue.site_id
                   AND result.crawl_queue_id = queue.id
                WHERE queue.tenant_id = @tenantId
                  AND queue.site_id = @siteId
                  AND queue.crawl_run_id = @toRunId
            ),
            paired AS
            (
                SELECT
                    COALESCE(baseline.normalized_url, after_page.normalized_url) AS normalized_url,
                    baseline.requested_url AS from_url,
                    after_page.requested_url AS to_url,
                    baseline.title AS from_title,
                    after_page.title AS to_title,
                    baseline.seo_score AS from_score,
                    after_page.seo_score AS to_score,
                    baseline.seo_coverage_percent AS from_coverage,
                    after_page.seo_coverage_percent AS to_coverage
                FROM from_pages AS baseline
                FULL OUTER JOIN to_pages AS after_page
                    ON after_page.normalized_url = baseline.normalized_url
            )
            """;

        long totalCount;
        long matchedPages;
        long improvedPages;
        long declinedPages;
        long unchangedPages;
        long newPages;
        long removedPages;
        long unscoredPages;
        decimal? fromAverageSeoScore;
        decimal? toAverageSeoScore;
        decimal? fromAverageCoveragePercent;
        decimal? toAverageCoveragePercent;

        await using (var summaryCommand = connection.CreateCommand())
        {
            summaryCommand.CommandText = pairedPagesCte + """
                SELECT
                    COUNT_BIG(*) AS total_count,
                    COALESCE(SUM(CASE WHEN from_url IS NOT NULL AND to_url IS NOT NULL THEN CONVERT(bigint, 1) ELSE CONVERT(bigint, 0) END), 0) AS matched_pages,
                    COALESCE(SUM(CASE WHEN from_score IS NOT NULL AND to_score IS NOT NULL AND to_score > from_score THEN CONVERT(bigint, 1) ELSE CONVERT(bigint, 0) END), 0) AS improved_pages,
                    COALESCE(SUM(CASE WHEN from_score IS NOT NULL AND to_score IS NOT NULL AND to_score < from_score THEN CONVERT(bigint, 1) ELSE CONVERT(bigint, 0) END), 0) AS declined_pages,
                    COALESCE(SUM(CASE WHEN from_score IS NOT NULL AND to_score IS NOT NULL AND to_score = from_score THEN CONVERT(bigint, 1) ELSE CONVERT(bigint, 0) END), 0) AS unchanged_pages,
                    COALESCE(SUM(CASE WHEN from_url IS NULL AND to_url IS NOT NULL THEN CONVERT(bigint, 1) ELSE CONVERT(bigint, 0) END), 0) AS new_pages,
                    COALESCE(SUM(CASE WHEN from_url IS NOT NULL AND to_url IS NULL THEN CONVERT(bigint, 1) ELSE CONVERT(bigint, 0) END), 0) AS removed_pages,
                    COALESCE(SUM(CASE WHEN from_url IS NOT NULL AND to_url IS NOT NULL AND (from_score IS NULL OR to_score IS NULL) THEN CONVERT(bigint, 1) ELSE CONVERT(bigint, 0) END), 0) AS unscored_pages,
                    AVG(from_score) AS from_average_seo_score,
                    AVG(to_score) AS to_average_seo_score,
                    AVG(CONVERT(decimal(9, 2), from_coverage)) AS from_average_coverage_percent,
                    AVG(CONVERT(decimal(9, 2), to_coverage)) AS to_average_coverage_percent
                FROM paired;
                """;

            AddParameter(summaryCommand, "@tenantId", tenantId, DbType.Guid);
            AddParameter(summaryCommand, "@siteId", siteId, DbType.Guid);
            AddParameter(summaryCommand, "@fromRunId", fromRunId, DbType.Guid);
            AddParameter(summaryCommand, "@toRunId", toRunId, DbType.Guid);

            await using var reader = await summaryCommand.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("The crawl-run comparison summary could not be read.");

            totalCount = reader.GetInt64(0);
            matchedPages = reader.GetInt64(1);
            improvedPages = reader.GetInt64(2);
            declinedPages = reader.GetInt64(3);
            unchangedPages = reader.GetInt64(4);
            newPages = reader.GetInt64(5);
            removedPages = reader.GetInt64(6);
            unscoredPages = reader.GetInt64(7);
            fromAverageSeoScore = reader.IsDBNull(8) ? null : reader.GetDecimal(8);
            toAverageSeoScore = reader.IsDBNull(9) ? null : reader.GetDecimal(9);
            fromAverageCoveragePercent = reader.IsDBNull(10) ? null : reader.GetDecimal(10);
            toAverageCoveragePercent = reader.IsDBNull(11) ? null : reader.GetDecimal(11);
        }

        var offset = ((long)page - 1L) * pageSize;
        var items = new List<CrawlRunComparisonPage>();

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = pairedPagesCte + """
                SELECT
                    normalized_url,
                    from_url,
                    to_url,
                    from_title,
                    to_title,
                    from_score,
                    to_score,
                    CASE
                        WHEN from_score IS NOT NULL AND to_score IS NOT NULL
                            THEN to_score - from_score
                        ELSE NULL
                    END AS score_delta,
                    CASE
                        WHEN from_url IS NULL THEN N'new'
                        WHEN to_url IS NULL THEN N'removed'
                        WHEN from_score IS NULL OR to_score IS NULL THEN N'unscored'
                        WHEN to_score > from_score THEN N'improved'
                        WHEN to_score < from_score THEN N'declined'
                        ELSE N'unchanged'
                    END AS change_type
                FROM paired
                ORDER BY
                    CASE
                        WHEN from_score IS NOT NULL AND to_score IS NOT NULL
                            THEN ABS(to_score - from_score)
                        ELSE CONVERT(decimal(9, 2), -1)
                    END DESC,
                    normalized_url
                OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY;
                """;

            AddParameter(command, "@tenantId", tenantId, DbType.Guid);
            AddParameter(command, "@siteId", siteId, DbType.Guid);
            AddParameter(command, "@fromRunId", fromRunId, DbType.Guid);
            AddParameter(command, "@toRunId", toRunId, DbType.Guid);
            AddParameter(command, "@offset", offset, DbType.Int64);
            AddParameter(command, "@pageSize", pageSize, DbType.Int32);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                items.Add(new CrawlRunComparisonPage(
                    reader.GetString(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetDecimal(5),
                    reader.IsDBNull(6) ? null : reader.GetDecimal(6),
                    reader.IsDBNull(7) ? null : reader.GetDecimal(7),
                    reader.GetString(8)));
            }
        }


        var issueChanges = new List<CrawlRunIssueComparison>();

        await using (var issueCommand = connection.CreateCommand())
        {
            issueCommand.CommandText = """
                WITH matched_pages AS
                (
                    SELECT DISTINCT from_queue.normalized_url
                    FROM dbo.crawl_queue AS from_queue
                    INNER JOIN dbo.crawl_page_results AS from_result
                        ON from_result.tenant_id = from_queue.tenant_id
                       AND from_result.site_id = from_queue.site_id
                       AND from_result.crawl_queue_id = from_queue.id
                    INNER JOIN dbo.crawl_queue AS to_queue
                        ON to_queue.tenant_id = from_queue.tenant_id
                       AND to_queue.site_id = from_queue.site_id
                       AND to_queue.normalized_url = from_queue.normalized_url
                    INNER JOIN dbo.crawl_page_results AS to_result
                        ON to_result.tenant_id = to_queue.tenant_id
                       AND to_result.site_id = to_queue.site_id
                       AND to_result.crawl_queue_id = to_queue.id
                    WHERE from_queue.tenant_id = @tenantId
                      AND from_queue.site_id = @siteId
                      AND from_queue.crawl_run_id = @fromRunId
                      AND to_queue.crawl_run_id = @toRunId
                ),
                from_page_issues AS
                (
                    SELECT DISTINCT
                        queue.normalized_url,
                        issue.code,
                        issue.category,
                        issue.severity,
                        issue.message,
                        issue.recommendation,
                        issue.evidence
                    FROM dbo.crawl_queue AS queue
                    INNER JOIN dbo.crawl_page_results AS result
                        ON result.tenant_id = queue.tenant_id
                       AND result.site_id = queue.site_id
                       AND result.crawl_queue_id = queue.id
                    INNER JOIN matched_pages AS matched
                        ON matched.normalized_url = queue.normalized_url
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
                    WHERE queue.tenant_id = @tenantId
                      AND queue.site_id = @siteId
                      AND queue.crawl_run_id = @fromRunId
                      AND NULLIF(issue.code, N'') IS NOT NULL
                ),
                to_page_issues AS
                (
                    SELECT DISTINCT
                        queue.normalized_url,
                        issue.code,
                        issue.category,
                        issue.severity,
                        issue.message,
                        issue.recommendation,
                        issue.evidence
                    FROM dbo.crawl_queue AS queue
                    INNER JOIN dbo.crawl_page_results AS result
                        ON result.tenant_id = queue.tenant_id
                       AND result.site_id = queue.site_id
                       AND result.crawl_queue_id = queue.id
                    INNER JOIN matched_pages AS matched
                        ON matched.normalized_url = queue.normalized_url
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
                    WHERE queue.tenant_id = @tenantId
                      AND queue.site_id = @siteId
                      AND queue.crawl_run_id = @toRunId
                      AND NULLIF(issue.code, N'') IS NOT NULL
                ),
                paired_issue_occurrences AS
                (
                    SELECT
                        COALESCE(baseline.code, after_page.code) AS code,
                        COALESCE(after_page.category, baseline.category) AS category,
                        COALESCE(after_page.severity, baseline.severity) AS severity,
                        COALESCE(after_page.message, baseline.message) AS message,
                        COALESCE(after_page.recommendation, baseline.recommendation) AS recommendation,
                        COALESCE(after_page.evidence, baseline.evidence) AS evidence,
                        CASE WHEN baseline.code IS NULL THEN CONVERT(bigint, 0) ELSE CONVERT(bigint, 1) END AS from_present,
                        CASE WHEN after_page.code IS NULL THEN CONVERT(bigint, 0) ELSE CONVERT(bigint, 1) END AS to_present
                    FROM from_page_issues AS baseline
                    FULL OUTER JOIN to_page_issues AS after_page
                        ON after_page.normalized_url = baseline.normalized_url
                       AND after_page.code = baseline.code
                ),
                issue_changes AS
                (
                    SELECT
                        code,
                        MAX(category) AS category,
                        MAX(severity) AS severity,
                        MAX(message) AS message,
                        MAX(recommendation) AS recommendation,
                        MAX(evidence) AS evidence,
                        SUM(from_present) AS from_affected_pages,
                        SUM(to_present) AS to_affected_pages,
                        SUM(CASE WHEN from_present = 0 AND to_present = 1 THEN CONVERT(bigint, 1) ELSE CONVERT(bigint, 0) END) AS added_page_occurrences,
                        SUM(CASE WHEN from_present = 1 AND to_present = 0 THEN CONVERT(bigint, 1) ELSE CONVERT(bigint, 0) END) AS resolved_page_occurrences
                    FROM paired_issue_occurrences
                    GROUP BY code
                )
                SELECT
                    code,
                    category,
                    severity,
                    message,
                    recommendation,
                    evidence,
                    from_affected_pages,
                    to_affected_pages,
                    added_page_occurrences,
                    resolved_page_occurrences,
                    to_affected_pages - from_affected_pages AS affected_pages_delta,
                    CASE
                        WHEN from_affected_pages = 0 THEN N'new'
                        WHEN to_affected_pages = 0 THEN N'resolved'
                        WHEN to_affected_pages > from_affected_pages THEN N'increased'
                        WHEN to_affected_pages < from_affected_pages THEN N'decreased'
                        ELSE N'unchanged'
                    END AS change_type
                FROM issue_changes
                ORDER BY
                    added_page_occurrences + resolved_page_occurrences DESC,
                    severity DESC,
                    code;
                """;

            AddParameter(issueCommand, "@tenantId", tenantId, DbType.Guid);
            AddParameter(issueCommand, "@siteId", siteId, DbType.Guid);
            AddParameter(issueCommand, "@fromRunId", fromRunId, DbType.Guid);
            AddParameter(issueCommand, "@toRunId", toRunId, DbType.Guid);

            await using var reader = await issueCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                issueChanges.Add(new CrawlRunIssueComparison(
                    reader.GetString(0),
                    reader.GetInt32(1),
                    reader.GetInt32(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.GetInt64(6),
                    reader.GetInt64(7),
                    reader.GetInt64(8),
                    reader.GetInt64(9),
                    reader.GetInt64(10),
                    reader.GetString(11)));
            }
        }

        return Ok(new
        {
            data = new
            {
                siteId,
                fromRunId,
                toRunId,
                summary = new
                {
                    matchedPages,
                    improvedPages,
                    declinedPages,
                    unchangedPages,
                    newPages,
                    removedPages,
                    unscoredPages,
                    fromAverageSeoScore,
                    toAverageSeoScore,
                    averageSeoScoreDelta = fromAverageSeoScore.HasValue && toAverageSeoScore.HasValue
                        ? toAverageSeoScore.Value - fromAverageSeoScore.Value
                        : (decimal?)null,
                    fromAverageCoveragePercent,
                    toAverageCoveragePercent
                },
                page,
                pageSize,
                totalCount,
                totalPages = totalCount == 0 ? 0L : (long)Math.Ceiling(totalCount / (double)pageSize),
                items,
                issueChanges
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
