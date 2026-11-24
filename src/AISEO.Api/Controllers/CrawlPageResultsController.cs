using System.Data;
using System.Data.Common;
using System.Text.Json;
using AISEO.Api.Middleware;
using AISEO.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AISEO.Api.Controllers;

[ApiController]
[Authorize]
[TenantScoped]
[Route("api/v1/sites/{siteId:guid}/pages")]
public sealed class CrawlPageResultsController(
    AppDbContext db,
    TenantContext tenantContext) : ControllerBase
{
    public sealed record PageResultListItem(
        Guid Id,
        Guid CrawlQueueId,
        string RequestedUrl,
        string FinalUrl,
        int? HttpStatus,
        string Title,
        string MetaDescription,
        string CanonicalUrl,
        int WordCount,
        decimal? SeoScore,
        int SeoCoveragePercent,
        string SeoScoringVersion,
        JsonElement? SeoScoreDetails,
        DateTimeOffset CrawledAt);

    [HttpGet]
    public async Task<IActionResult> List(
        Guid siteId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        if (page < 1)
            return BadRequest(new { error = new { code = "PAGE_INVALID", message = "Page must be greater than zero." } });

        if (pageSize is < 1 or > 100)
            return BadRequest(new { error = new { code = "PAGE_SIZE_INVALID", message = "Page size must be between 1 and 100." } });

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
                FROM dbo.crawl_page_results
                WHERE tenant_id = @tenantId AND site_id = @siteId;
                """;
            AddParameter(countCommand, "@tenantId", tenantId, DbType.Guid);
            AddParameter(countCommand, "@siteId", siteId, DbType.Guid);
            totalCount = Convert.ToInt64(await countCommand.ExecuteScalarAsync(cancellationToken));
        }

        var offset = ((long)page - 1L) * pageSize;
        var items = new List<PageResultListItem>();

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT
                    id,
                    crawl_queue_id,
                    requested_url,
                    final_url,
                    http_status,
                    title,
                    meta_description,
                    canonical_url,
                    word_count,
                    seo_score,
                    seo_coverage_percent,
                    seo_scoring_version,
                    seo_score_json,
                    crawled_at
                FROM dbo.crawl_page_results
                WHERE tenant_id = @tenantId AND site_id = @siteId
                ORDER BY crawled_at DESC, id DESC
                OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY;
                """;

            AddParameter(command, "@tenantId", tenantId, DbType.Guid);
            AddParameter(command, "@siteId", siteId, DbType.Guid);
            AddParameter(command, "@offset", offset, DbType.Int64);
            AddParameter(command, "@pageSize", pageSize, DbType.Int32);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                items.Add(new PageResultListItem(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? (int?)null : reader.GetInt32(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetString(7),
                    reader.GetInt32(8),
                    reader.IsDBNull(9) ? null : reader.GetDecimal(9),
                    reader.GetInt32(10),
                    reader.GetString(11),
                    ReadJsonObject(reader.GetString(12), "scoringVersion"),
                    reader.GetFieldValue<DateTimeOffset>(13)));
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

    [HttpGet("{pageResultId:guid}")]
    public async Task<IActionResult> GetById(
        Guid siteId,
        Guid pageResultId,
        CancellationToken cancellationToken)
    {
        var tenantId = tenantContext.TenantId
            ?? throw new InvalidOperationException("Tenant context is missing.");

        var siteExists = await db.Sites.AsNoTracking()
            .AnyAsync(site => site.Id == siteId && site.Status != "archived", cancellationToken);

        if (!siteExists)
            return NotFound(new { error = new { code = "SITE_NOT_FOUND", message = "The requested site was not found." } });

        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            throw new InvalidOperationException("Tenant-scoped SQL connection is not open.");

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                id,
                crawl_queue_id,
                requested_url,
                final_url,
                http_status,
                content_type,
                title,
                meta_description,
                canonical_url,
                robots,
                language,
                word_count,
                seo_score,
                seo_coverage_percent,
                seo_scoring_version,
                seo_score_json,
                analysis_json,
                crawled_at
            FROM dbo.crawl_page_results
            WHERE tenant_id = @tenantId
              AND site_id = @siteId
              AND id = @pageResultId;
            """;

        AddParameter(command, "@tenantId", tenantId, DbType.Guid);
        AddParameter(command, "@siteId", siteId, DbType.Guid);
        AddParameter(command, "@pageResultId", pageResultId, DbType.Guid);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return NotFound(new { error = new { code = "PAGE_RESULT_NOT_FOUND", message = "The requested page result was not found." } });

        return Ok(new
        {
            data = new
            {
                id = reader.GetGuid(0),
                crawlQueueId = reader.GetGuid(1),
                requestedUrl = reader.GetString(2),
                finalUrl = reader.GetString(3),
                httpStatus = reader.IsDBNull(4) ? (int?)null : reader.GetInt32(4),
                contentType = reader.IsDBNull(5) ? null : reader.GetString(5),
                title = reader.GetString(6),
                metaDescription = reader.GetString(7),
                canonicalUrl = reader.GetString(8),
                robots = reader.GetString(9),
                language = reader.GetString(10),
                wordCount = reader.GetInt32(11),
                seoScore = reader.IsDBNull(12) ? (decimal?)null : reader.GetDecimal(12),
                seoCoveragePercent = reader.GetInt32(13),
                seoScoringVersion = reader.GetString(14),
                seoScoreDetails = ReadJsonObject(reader.GetString(15), "scoringVersion"),
                analysis = ReadJsonObject(reader.GetString(16)),
                crawledAt = reader.GetFieldValue<DateTimeOffset>(17)
            }
        });
    }

    private static JsonElement? ReadJsonObject(string json, string? requiredProperty = null)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return null;

        if (requiredProperty is not null &&
            !document.RootElement.TryGetProperty(requiredProperty, out _))
            return null;

        return document.RootElement.Clone();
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
