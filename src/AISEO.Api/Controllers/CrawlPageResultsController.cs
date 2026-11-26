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

    public sealed record PageCollection<T>(int TotalCount, IReadOnlyList<T> Items);
    public sealed record PageHeadingItem(string Level, string Text);
    public sealed record PageLinkItem(string Url, string AnchorText, string Rel, bool IsInternal, bool IsNoFollow);
    public sealed record PageImageItem(string Url, string AltText, bool HasAltAttribute);
    public sealed record AlternateLanguageItem(string Language, string Url);
    public sealed record StructuredDataItem(JsonElement JsonLd, IReadOnlyList<string> Types);

    [HttpGet]
    public async Task<IActionResult> List(
        Guid siteId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] Guid? crawlRunId = null,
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

        Guid? effectiveRunId = crawlRunId;
        if (effectiveRunId.HasValue)
        {
            var runExists = await db.CrawlRuns.AsNoTracking()
                .AnyAsync(run => run.Id == effectiveRunId.Value && run.SiteId == siteId, cancellationToken);
            if (!runExists)
                return NotFound(new { error = new { code = "CRAWL_RUN_NOT_FOUND", message = "The requested crawl run was not found." } });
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

        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            throw new InvalidOperationException("Tenant-scoped SQL connection is not open.");

        long totalCount;
        await using (var countCommand = connection.CreateCommand())
        {
            countCommand.CommandText = """
                SELECT COUNT_BIG(*)
                FROM dbo.crawl_page_results AS result
                INNER JOIN dbo.crawl_queue AS queue
                    ON queue.id = result.crawl_queue_id
                   AND queue.tenant_id = result.tenant_id
                   AND queue.site_id = result.site_id
                WHERE result.tenant_id = @tenantId
                  AND result.site_id = @siteId
                  AND queue.crawl_run_id = @crawlRunId;
                """;
            AddParameter(countCommand, "@tenantId", tenantId, DbType.Guid);
            AddParameter(countCommand, "@siteId", siteId, DbType.Guid);
            AddParameter(countCommand, "@crawlRunId", effectiveRunId.HasValue ? (object)effectiveRunId.Value : DBNull.Value, DbType.Guid);
            totalCount = Convert.ToInt64(await countCommand.ExecuteScalarAsync(cancellationToken));
        }

        var offset = ((long)page - 1L) * pageSize;
        var items = new List<PageResultListItem>();

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT
                    result.id,
                    result.crawl_queue_id,
                    result.requested_url,
                    result.final_url,
                    result.http_status,
                    result.title,
                    result.meta_description,
                    result.canonical_url,
                    result.word_count,
                    result.seo_score,
                    result.seo_coverage_percent,
                    result.seo_scoring_version,
                    result.seo_score_json,
                    result.crawled_at
                FROM dbo.crawl_page_results AS result
                INNER JOIN dbo.crawl_queue AS queue
                    ON queue.id = result.crawl_queue_id
                   AND queue.tenant_id = result.tenant_id
                   AND queue.site_id = result.site_id
                WHERE result.tenant_id = @tenantId
                  AND result.site_id = @siteId
                  AND queue.crawl_run_id = @crawlRunId
                ORDER BY result.crawled_at DESC, result.id DESC
                OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY;
                """;

            AddParameter(command, "@tenantId", tenantId, DbType.Guid);
            AddParameter(command, "@siteId", siteId, DbType.Guid);
            AddParameter(command, "@crawlRunId", effectiveRunId.HasValue ? (object)effectiveRunId.Value : DBNull.Value, DbType.Guid);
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
                crawlRunId = effectiveRunId,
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

        Guid id;
        Guid crawlQueueId;
        string requestedUrl;
        string finalUrl;
        int? httpStatus;
        string? contentType;
        string title;
        string metaDescription;
        string canonicalUrl;
        string robots;
        string language;
        int wordCount;
        decimal? seoScore;
        int seoCoveragePercent;
        string seoScoringVersion;
        JsonElement? seoScoreDetails;
        JsonElement? analysis;
        DateTimeOffset crawledAt;

        await using (var command = connection.CreateCommand())
        {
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

            id = reader.GetGuid(0);
            crawlQueueId = reader.GetGuid(1);
            requestedUrl = reader.GetString(2);
            finalUrl = reader.GetString(3);
            httpStatus = reader.IsDBNull(4) ? (int?)null : reader.GetInt32(4);
            contentType = reader.IsDBNull(5) ? null : reader.GetString(5);
            title = reader.GetString(6);
            metaDescription = reader.GetString(7);
            canonicalUrl = reader.GetString(8);
            robots = reader.GetString(9);
            language = reader.GetString(10);
            wordCount = reader.GetInt32(11);
            seoScore = reader.IsDBNull(12) ? (decimal?)null : reader.GetDecimal(12);
            seoCoveragePercent = reader.GetInt32(13);
            seoScoringVersion = reader.GetString(14);
            seoScoreDetails = ReadJsonObject(reader.GetString(15), "scoringVersion");
            analysis = ReadJsonObject(reader.GetString(16));
            crawledAt = reader.GetFieldValue<DateTimeOffset>(17);
        }

        // Child collections are read after the parent reader is disposed. Every
        // query is explicitly constrained by tenant and page-result identifiers.
        // The API returns at most 100 ordered rows per collection to keep detail
        // responses bounded while exposing the full collection count.
        var headings = await ReadCollectionAsync(
            connection,
            """
            SELECT TOP (100) level, heading_text, COUNT_BIG(*) OVER() AS total_count
            FROM dbo.crawl_page_headings
            WHERE tenant_id = @tenantId AND page_result_id = @pageResultId
            ORDER BY position;
            """,
            tenantId, pageResultId,
            reader => new PageHeadingItem(reader.GetString(0), reader.GetString(1)),
            cancellationToken);

        var links = await ReadCollectionAsync(
            connection,
            """
            SELECT TOP (100) url, anchor_text, rel, is_internal, is_nofollow,
                   COUNT_BIG(*) OVER() AS total_count
            FROM dbo.crawl_page_links
            WHERE tenant_id = @tenantId AND page_result_id = @pageResultId
            ORDER BY position;
            """,
            tenantId, pageResultId,
            reader => new PageLinkItem(
                reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.GetBoolean(3), reader.GetBoolean(4)),
            cancellationToken);

        var images = await ReadCollectionAsync(
            connection,
            """
            SELECT TOP (100) url, alt_text, has_alt_attribute,
                   COUNT_BIG(*) OVER() AS total_count
            FROM dbo.crawl_page_images
            WHERE tenant_id = @tenantId AND page_result_id = @pageResultId
            ORDER BY position;
            """,
            tenantId, pageResultId,
            reader => new PageImageItem(
                reader.GetString(0), reader.GetString(1), reader.GetBoolean(2)),
            cancellationToken);

        var alternateLanguages = await ReadCollectionAsync(
            connection,
            """
            SELECT TOP (100) language, url, COUNT_BIG(*) OVER() AS total_count
            FROM dbo.crawl_page_alternate_languages
            WHERE tenant_id = @tenantId AND page_result_id = @pageResultId
            ORDER BY position;
            """,
            tenantId, pageResultId,
            reader => new AlternateLanguageItem(reader.GetString(0), reader.GetString(1)),
            cancellationToken);

        var structuredData = await ReadCollectionAsync(
            connection,
            """
            SELECT TOP (100) json_ld, types_json, COUNT_BIG(*) OVER() AS total_count
            FROM dbo.crawl_page_structured_data
            WHERE tenant_id = @tenantId AND page_result_id = @pageResultId
            ORDER BY position;
            """,
            tenantId, pageResultId,
            reader => new StructuredDataItem(
                ParseJsonElement(reader.GetString(0)),
                JsonSerializer.Deserialize<string[]>(reader.GetString(1)) ?? Array.Empty<string>()),
            cancellationToken);

        return Ok(new
        {
            data = new
            {
                id,
                crawlQueueId,
                requestedUrl,
                finalUrl,
                httpStatus,
                contentType,
                title,
                metaDescription,
                canonicalUrl,
                robots,
                language,
                wordCount,
                seoScore,
                seoCoveragePercent,
                seoScoringVersion,
                seoScoreDetails,
                analysis,
                crawledAt,
                headings,
                links,
                images,
                alternateLanguages,
                structuredData
            }
        });
    }

    private static async Task<PageCollection<T>> ReadCollectionAsync<T>(
        DbConnection connection,
        string sql,
        Guid tenantId,
        Guid pageResultId,
        Func<DbDataReader, T> map,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        AddParameter(command, "@tenantId", tenantId, DbType.Guid);
        AddParameter(command, "@pageResultId", pageResultId, DbType.Guid);

        var items = new List<T>();
        long totalCount = 0;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            totalCount = reader.GetInt64(reader.FieldCount - 1);
            items.Add(map(reader));
        }

        return new PageCollection<T>(
            (int)Math.Min(totalCount, int.MaxValue),
            items);
    }

    private static JsonElement ParseJsonElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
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
