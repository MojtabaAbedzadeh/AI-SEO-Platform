using System.Data;
using System.Net;
using System.Text;
using System.Text.Json;
using AISEO.Application.SeoScoring.Models;
using AISEO.Application.SeoScoring.Services;
using AISEO.Crawler.Http;
using AISEO.Crawler.Parsing;
using AISEO.Crawler.Robots;
using AISEO.Crawler.Sitemaps;
using AISEO.Crawler.Frontier;
using AISEO.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AISEO.Worker;

/// <summary>
/// Polls the durable SQL queue one tenant at a time. SQL Server is the source
/// of truth; leases make claims safe across multiple worker processes.
/// </summary>
public sealed class DurableCrawlWorker(
    IServiceScopeFactory scopeFactory,
    SafeCrawlerHttpClient httpClient,
    HtmlPageParser parser,
    RobotsTxtService robotsTxtService,
    SitemapDiscoveryService sitemapDiscoveryService,
    SeoScoringService seoScoringService,
    IOptions<CrawlWorkerOptions> options,
    ILogger<DurableCrawlWorker> logger) : BackgroundService
{
    private readonly CrawlWorkerOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _options.Validate();
        logger.LogInformation(
            "Durable crawl worker started. Poll={PollSeconds}s Lease={LeaseSeconds}s MaxAttempts={MaxAttempts}",
            _options.PollIntervalSeconds, _options.LeaseDurationSeconds, _options.MaxAttempts);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessOneItemPerTenantAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Unexpected error while polling the durable crawl queue.");
            }

            await Task.Delay(TimeSpan.FromSeconds(_options.PollIntervalSeconds), stoppingToken);
        }

        logger.LogInformation("Durable crawl worker stopped.");
    }

    private async Task ProcessOneItemPerTenantAsync(CancellationToken cancellationToken)
    {
        List<Guid> tenantIds;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            tenantIds = await db.Tenants.AsNoTracking()
                .Where(tenant => tenant.Status == "active")
                .Select(tenant => tenant.Id)
                .ToListAsync(cancellationToken);
        }

        foreach (var tenantId in tenantIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await ProcessTenantAsync(tenantId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Crawl processing failed for tenant {TenantId}.", tenantId);
            }
        }
    }

    private async Task ProcessTenantAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var tenantContext = scope.ServiceProvider.GetRequiredService<TenantContext>();
        tenantContext.Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var item = await WithTenantConnectionAsync(
            db, tenantId,
            connection => ClaimNextAsync(connection, tenantId, cancellationToken),
            cancellationToken);

        if (item is null)
            return;

        logger.LogInformation(
            "Claimed crawl item {QueueId} for tenant {TenantId}, site {SiteId}, attempt {Attempt}.",
            item.Id, tenantId, item.SiteId, item.AttemptCount);

        try
        {
            var requestedUri = new Uri(item.Url, UriKind.Absolute);
            var robotsPolicy = await robotsTxtService.GetPolicyAsync(requestedUri, cancellationToken);
            var robotsDecision = CrawlAdmissionPolicy.EvaluatePage(
                requestedUri, robotsPolicy, _options.UserAgent);

            logger.LogInformation(
                "Robots policy for {Origin}: status={RobotsStatus}, decision={Decision}, matchedRule={MatchedRule}.",
                requestedUri.GetLeftPart(UriPartial.Authority),
                robotsPolicy.Status,
                robotsDecision.Reason,
                robotsDecision.MatchedRule);

            var sitemapResult = await sitemapDiscoveryService.DiscoverAsync(
                requestedUri, robotsPolicy, _options.UserAgent, cancellationToken);
            if (sitemapResult.Urls.Count > 0 && _options.MaxDepth > 0)
            {
                await EnqueueSitemapUrlsAsync(
                    db, tenantId, item, sitemapResult, robotsPolicy, cancellationToken);
            }

            logger.LogInformation(
                "Sitemap discovery for {Origin}: sitemaps={SitemapsFetched}, urls={UrlCount}, rejected={RejectedCount}, errors={ErrorCount}.",
                requestedUri.GetLeftPart(UriPartial.Authority),
                sitemapResult.SitemapsFetched,
                sitemapResult.Urls.Count,
                sitemapResult.RejectedCount,
                sitemapResult.Errors.Count);

            foreach (var sitemapError in sitemapResult.Errors)
            {
                logger.LogWarning(
                    "Sitemap discovery issue for {Origin}: {Error}.",
                    requestedUri.GetLeftPart(UriPartial.Authority),
                    sitemapError);
            }

            if (!robotsDecision.IsAllowed)
            {
                await RecordSkippedAsync(
                    db,
                    tenantId,
                    item,
                    "ROBOTS_DISALLOWED",
                    $"robots.txt status={robotsPolicy.Status}; {robotsDecision.Reason}; {robotsDecision.MatchedRule ?? "No matching Allow rule."}",
                    cancellationToken);
                return;
            }

            var fetch = await httpClient.FetchAsync(
                item.Url,
                cancellationToken,
                uri => CrawlAdmissionPolicy.IsSameOrigin(requestedUri, uri) &&
                       robotsPolicy.IsAllowed(uri, _options.UserAgent));
            if (!fetch.Success || fetch.FinalUri is null || fetch.Content is null)
            {
                if (fetch.ErrorCode == "ROBOTS_DISALLOWED")
                {
                    await RecordSkippedAsync(
                        db, tenantId, item, "ROBOTS_DISALLOWED",
                        fetch.ErrorMessage ?? "A redirect target was disallowed by robots policy.",
                        cancellationToken);
                    return;
                }

                await RecordFailureAsync(
                    db, tenantId, item,
                    fetch.ErrorCode ?? "FETCH_FAILED",
                    fetch.ErrorMessage ?? "The page could not be fetched.",
                    IsRetryable(fetch.StatusCode, fetch.ErrorCode),
                    cancellationToken);
                return;
            }

            var finalRobotsDecision = robotsPolicy.Evaluate(fetch.FinalUri, _options.UserAgent);
            var html = Encoding.UTF8.GetString(fetch.Content);
            var parsedAnalysis = parser.Parse(html, fetch.FinalUri, fetch.StatusCode, fetch.XRobotsTagValues, _options.UserAgent);
            var analysis = parsedAnalysis with
            {
                RobotsAllowed = finalRobotsDecision.IsAllowed,
                RobotsPolicyStatus = robotsPolicy.Status,
                RobotsDecision = $"requested={robotsDecision.Reason}:{robotsDecision.MatchedRule}; final={finalRobotsDecision.Reason}:{finalRobotsDecision.MatchedRule}",
                DiscoverySource = item.DiscoverySource
            };
            var seoScore = seoScoringService.Score(CrawlSeoScoreMapper.FromAnalysis(analysis));

            await WithTenantConnectionAsync(
                db,
                tenantId,
                async connection =>
                {
                    var pageResultId = await PersistPageResultAsync(
                        connection, tenantId, item, fetch.StatusCode, fetch.ContentType,
                        analysis, seoScore, cancellationToken);
                    if (pageResultId is null)
                    {
                        logger.LogWarning(
                            "Lease was lost before persisting page result for crawl item {QueueId}.",
                            item.Id);
                        return true;
                    }

                    var childrenPersisted = await PersistNormalizedPageDataAsync(
                        connection, tenantId, item, pageResultId.Value, analysis, cancellationToken);
                    if (!childrenPersisted)
                    {
                        logger.LogWarning(
                            "Lease was lost before persisting normalized page data for crawl item {QueueId}.",
                            item.Id);
                        return true;
                    }

                    await using (var completionTransaction = await connection.BeginTransactionAsync(cancellationToken))
                    {
                        // Hold the queue row lock until discovered links, item completion,
                        // and run finalization commit together. This prevents an expired
                        // worker lease from adding children after another worker completes
                        // the run.
                        var ownsLease = await ScalarInTransactionAsync(
                            connection,
                            completionTransaction,
                            """
                            SELECT CASE WHEN EXISTS
                            (
                                SELECT 1
                                FROM dbo.crawl_queue WITH (UPDLOCK, HOLDLOCK)
                                WHERE id = @id
                                  AND tenant_id = @tenantId
                                  AND status = N'leased'
                                  AND lease_token = @leaseToken
                                  AND lease_expires_at > SYSUTCDATETIME()
                            ) THEN 1 ELSE 0 END;
                            """,
                            cancellationToken,
                            ("@id", item.Id, DbType.Guid),
                            ("@tenantId", tenantId, DbType.Guid),
                            ("@leaseToken", item.LeaseToken, DbType.String));

                        if (Convert.ToInt32(ownsLease) != 1)
                        {
                            await completionTransaction.RollbackAsync(cancellationToken);
                            logger.LogWarning(
                                "Lease expired or was replaced before completing crawl item {QueueId}; discovered links were not enqueued.",
                                item.Id);
                            return true;
                        }

                        await EnqueueDiscoveredLinksAsync(
                            connection, completionTransaction, tenantId, item, analysis, robotsPolicy, cancellationToken);

                        var updated = await ExecuteInTransactionAsync(connection, completionTransaction, """
                            UPDATE dbo.crawl_queue
                            SET status = N'completed',
                                lease_token = NULL,
                                lease_expires_at = NULL,
                                last_error_code = NULL,
                                last_error_message = NULL,
                                completed_at = SYSUTCDATETIME()
                            WHERE id = @id
                              AND tenant_id = @tenantId
                              AND status = N'leased'
                              AND lease_token = @leaseToken;
                            """,
                            cancellationToken,
                            ("@id", item.Id, DbType.Guid),
                            ("@tenantId", tenantId, DbType.Guid),
                            ("@leaseToken", item.LeaseToken, DbType.String));

                        if (updated != 1)
                        {
                            await completionTransaction.RollbackAsync(cancellationToken);
                            logger.LogWarning(
                                "Lease was lost before completing crawl item {QueueId}; completion was not applied.",
                                item.Id);
                            return true;
                        }

                        // A site becomes active after its first successfully persisted page.
                        // Do not reactivate a site that was archived or paused during the crawl.
                        await ExecuteInTransactionAsync(connection, completionTransaction, """
                            UPDATE dbo.sites
                            SET status = N'active'
                            WHERE id = @siteId
                              AND tenant_id = @tenantId
                              AND status = N'pending';
                            """,
                            cancellationToken,
                            ("@siteId", item.SiteId, DbType.Guid),
                            ("@tenantId", tenantId, DbType.Guid));

                        await ExecuteInTransactionAsync(connection, completionTransaction, """
                            UPDATE dbo.crawl_runs
                            SET status = CASE
                                    WHEN EXISTS
                                    (
                                        SELECT 1 FROM dbo.crawl_queue
                                        WHERE tenant_id = @tenantId
                                          AND crawl_run_id = @crawlRunId
                                          AND status = N'failed'
                                    )
                                    THEN CASE
                                        WHEN EXISTS
                                        (
                                            SELECT 1 FROM dbo.crawl_queue
                                            WHERE tenant_id = @tenantId
                                              AND crawl_run_id = @crawlRunId
                                              AND status IN (N'completed', N'skipped')
                                        )
                                        THEN N'completed_with_errors'
                                        ELSE N'failed'
                                    END
                                    ELSE N'completed'
                                END,
                                completed_at = SYSUTCDATETIME()
                            WHERE id = @crawlRunId
                              AND tenant_id = @tenantId
                              AND site_id = @siteId
                              AND status IN (N'queued', N'running')
                              AND NOT EXISTS
                              (
                                  SELECT 1 FROM dbo.crawl_queue
                                  WHERE tenant_id = @tenantId
                                    AND crawl_run_id = @crawlRunId
                                    AND status IN (N'pending', N'leased')
                              );
                            """,
                            cancellationToken,
                            ("@tenantId", tenantId, DbType.Guid),
                            ("@crawlRunId", item.CrawlRunId, DbType.Guid),
                            ("@siteId", item.SiteId, DbType.Guid));

                        await completionTransaction.CommitAsync(cancellationToken);
                    }

                    logger.LogInformation(
                        "Completed {Url}. HTTP {Status}; title length {TitleLength}; words {WordCount}; links {LinkCount}; images {ImageCount}.",
                        item.Url, (int?)fetch.StatusCode, analysis.Title.Length,
                        analysis.WordCount, analysis.Links.Count, analysis.Images.Count);
                    return true;
                },
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Leave the lease to expire. A different worker can safely reclaim it.
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Processing crawl item {QueueId} failed.", item.Id);
            await RecordFailureAsync(
                db, tenantId, item, "PROCESSING_ERROR",
                exception.Message, retryable: true, cancellationToken);
        }
    }

    private async Task<ClaimedCrawl?> ClaimNextAsync(
        System.Data.Common.DbConnection connection,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            ;WITH candidate AS
            (
                SELECT TOP (1) *
                FROM dbo.crawl_queue WITH (UPDLOCK, READPAST, ROWLOCK)
                WHERE tenant_id = @tenantId
                  AND
                  (
                      (status = N'pending' AND available_at <= SYSUTCDATETIME())
                      OR
                      (status = N'leased' AND lease_expires_at <= SYSUTCDATETIME())
                  )
                ORDER BY available_at, created_at, id
            )
            UPDATE candidate
            SET status = N'leased',
                attempt_count = attempt_count + 1,
                lease_token = @leaseToken,
                lease_expires_at = DATEADD(SECOND, @leaseSeconds, SYSUTCDATETIME()),
                started_at = COALESCE(started_at, SYSUTCDATETIME())
            OUTPUT inserted.id, inserted.site_id, inserted.crawl_run_id, inserted.url,
                   inserted.depth, inserted.attempt_count, inserted.lease_token, inserted.discovery_source;
            """;

        AddParameter(command, "@tenantId", tenantId, DbType.Guid);
        var leaseToken = Guid.NewGuid().ToString("N");
        AddParameter(command, "@leaseToken", leaseToken, DbType.String);
        AddParameter(command, "@leaseSeconds", _options.LeaseDurationSeconds, DbType.Int32);

        ClaimedCrawl claimed;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                return null;

            claimed = new ClaimedCrawl(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetGuid(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.GetString(6),
                reader.GetString(7));
        }

        {
            await ExecuteAsync(connection, """
                UPDATE dbo.crawl_runs
                SET status = N'running',
                    started_at = COALESCE(started_at, SYSUTCDATETIME())
                WHERE id = @crawlRunId
                  AND tenant_id = @tenantId
                  AND status IN (N'queued', N'running');
                """,
                cancellationToken,
                ("@crawlRunId", claimed.CrawlRunId, DbType.Guid),
                ("@tenantId", tenantId, DbType.Guid));
        }

        return claimed;
    }


    private static async Task<Guid?> PersistPageResultAsync(
        System.Data.Common.DbConnection connection,
        Guid tenantId,
        ClaimedCrawl item,
        HttpStatusCode? statusCode,
        string? contentType,
        HtmlPageAnalysis analysis,
        SeoScoreResult seoScore,
        CancellationToken cancellationToken)
    {
        var analysisJson = JsonSerializer.Serialize(analysis);
        var seoScoreJson = JsonSerializer.Serialize(
            seoScore,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var result = await ScalarAsync(connection, """
            DECLARE @pageResultId uniqueidentifier;

            SELECT @pageResultId = id
            FROM dbo.crawl_page_results WITH (UPDLOCK, HOLDLOCK)
            WHERE crawl_queue_id = @queueId AND tenant_id = @tenantId;

            IF EXISTS
            (
                SELECT 1 FROM dbo.crawl_queue
                WHERE id = @queueId
                  AND tenant_id = @tenantId
                  AND status = N'leased'
                  AND lease_token = @leaseToken
            )
            BEGIN
                SET @pageResultId = COALESCE(@pageResultId, @newResultId);

                UPDATE dbo.crawl_page_results
                SET site_id = @siteId,
                    requested_url = @requestedUrl,
                    final_url = @finalUrl,
                    http_status = @httpStatus,
                    content_type = @contentType,
                    title = @title,
                    meta_description = @metaDescription,
                    canonical_url = @canonicalUrl,
                    robots = @robots,
                    x_robots_tag = @xRobotsTag,
                    effective_robots = @effectiveRobots,
                    is_noindex = @isNoIndex,
                    is_nofollow = @isNoFollow,
                    robots_allowed = @robotsAllowed,
                    robots_policy_status = @robotsPolicyStatus,
                    robots_decision = @robotsDecision,
                    discovery_source = @discoverySource,
                    language = @language,
                    word_count = @wordCount,
                    h1_count = @h1Count,
                    h2_count = @h2Count,
                    internal_link_count = @internalLinkCount,
                    external_link_count = @externalLinkCount,
                    images_missing_alt_count = @imagesMissingAltCount,
                    seo_score = @seoScore,
                    seo_coverage_percent = @seoCoveragePercent,
                    seo_scoring_version = @seoScoringVersion,
                    seo_score_json = @seoScoreJson,
                    analysis_json = @analysisJson,
                    crawled_at = SYSUTCDATETIME()
                WHERE id = @pageResultId;

                IF @@ROWCOUNT = 0
                BEGIN
                    INSERT dbo.crawl_page_results
                    (
                        id, tenant_id, site_id, crawl_queue_id, requested_url, final_url,
                        http_status, content_type, title, meta_description, canonical_url,
                        robots, x_robots_tag, effective_robots, is_noindex, is_nofollow,
                        robots_allowed, robots_policy_status, robots_decision, discovery_source,
                        language, word_count, h1_count, h2_count,
                        internal_link_count, external_link_count, images_missing_alt_count,
                        seo_score, seo_coverage_percent, seo_scoring_version, seo_score_json,
                        analysis_json, crawled_at
                    )
                    VALUES
                    (
                        @pageResultId, @tenantId, @siteId, @queueId, @requestedUrl, @finalUrl,
                        @httpStatus, @contentType, @title, @metaDescription, @canonicalUrl,
                        @robots, @xRobotsTag, @effectiveRobots, @isNoIndex, @isNoFollow,
                        @robotsAllowed, @robotsPolicyStatus, @robotsDecision, @discoverySource,
                        @language, @wordCount, @h1Count, @h2Count,
                        @internalLinkCount, @externalLinkCount, @imagesMissingAltCount,
                        @seoScore, @seoCoveragePercent, @seoScoringVersion, @seoScoreJson,
                        @analysisJson, SYSUTCDATETIME()
                    );
                END;

                SELECT @pageResultId;
            END
            ELSE
                SELECT CAST(NULL AS uniqueidentifier);
            """,
            cancellationToken,
            ("@queueId", item.Id, DbType.Guid),
            ("@tenantId", tenantId, DbType.Guid),
            ("@leaseToken", item.LeaseToken, DbType.String),
            ("@newResultId", Guid.NewGuid(), DbType.Guid),
            ("@siteId", item.SiteId, DbType.Guid),
            ("@requestedUrl", item.Url, DbType.String),
            ("@finalUrl", Limit(analysis.RequestedUrl, 2048), DbType.String),
            ("@httpStatus", statusCode.HasValue ? (object)(int)statusCode.Value : DBNull.Value, DbType.Int32),
            ("@contentType", contentType is null ? DBNull.Value : contentType, DbType.String),
            ("@title", analysis.Title, DbType.String),
            ("@metaDescription", analysis.MetaDescription, DbType.String),
            ("@canonicalUrl", Limit(analysis.CanonicalUrl, 2048), DbType.String),
            ("@robots", Limit(analysis.Robots, 500), DbType.String),
            ("@xRobotsTag", Limit(analysis.XRobotsTag, 1000), DbType.String),
            ("@effectiveRobots", Limit(analysis.EffectiveRobots, 500), DbType.String),
            ("@isNoIndex", analysis.IsNoIndex, DbType.Boolean),
            ("@isNoFollow", analysis.IsNoFollow, DbType.Boolean),
            ("@robotsAllowed", analysis.RobotsAllowed, DbType.Boolean),
            ("@robotsPolicyStatus", Limit(analysis.RobotsPolicyStatus, 24), DbType.String),
            ("@robotsDecision", Limit(analysis.RobotsDecision, 1000), DbType.String),
            ("@discoverySource", Limit(analysis.DiscoverySource, 32), DbType.String),
            ("@language", Limit(analysis.Language, 32), DbType.String),
            ("@wordCount", analysis.WordCount, DbType.Int32),
            ("@h1Count", analysis.H1Count, DbType.Int32),
            ("@h2Count", analysis.H2Count, DbType.Int32),
            ("@internalLinkCount", analysis.InternalLinkCount, DbType.Int32),
            ("@externalLinkCount", analysis.ExternalLinkCount, DbType.Int32),
            ("@imagesMissingAltCount", analysis.ImagesMissingAltCount, DbType.Int32),
            ("@seoScore", seoScore.OverallScore.HasValue ? (object)seoScore.OverallScore.Value : DBNull.Value, DbType.Decimal),
            ("@seoCoveragePercent", seoScore.CoveragePercent, DbType.Int32),
            ("@seoScoringVersion", seoScore.ScoringVersion, DbType.String),
            ("@seoScoreJson", seoScoreJson, DbType.String),
            ("@analysisJson", analysisJson, DbType.String));

        return result is Guid id ? id : null;
    }

    private static async Task<bool> PersistNormalizedPageDataAsync(
        System.Data.Common.DbConnection connection,
        Guid tenantId,
        ClaimedCrawl item,
        Guid pageResultId,
        HtmlPageAnalysis analysis,
        CancellationToken cancellationToken)
    {
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            var hasLease = await ScalarInTransactionAsync(connection, transaction, """
                SELECT CASE WHEN EXISTS
                (
                    SELECT 1 FROM dbo.crawl_queue
                    WHERE id = @queueId
                      AND tenant_id = @tenantId
                      AND status = N'leased'
                      AND lease_token = @leaseToken
                ) THEN 1 ELSE 0 END;
                """,
                cancellationToken,
                ("@queueId", item.Id, DbType.Guid),
                ("@tenantId", tenantId, DbType.Guid),
                ("@leaseToken", item.LeaseToken, DbType.String));

            if (Convert.ToInt32(hasLease) != 1)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }

            await ExecuteInTransactionAsync(connection, transaction, """
                DELETE FROM dbo.crawl_page_headings
                    WHERE tenant_id = @tenantId AND page_result_id = @pageResultId;
                DELETE FROM dbo.crawl_page_links
                    WHERE tenant_id = @tenantId AND page_result_id = @pageResultId;
                DELETE FROM dbo.crawl_page_images
                    WHERE tenant_id = @tenantId AND page_result_id = @pageResultId;
                DELETE FROM dbo.crawl_page_alternate_languages
                    WHERE tenant_id = @tenantId AND page_result_id = @pageResultId;
                DELETE FROM dbo.crawl_page_structured_data
                    WHERE tenant_id = @tenantId AND page_result_id = @pageResultId;
                """,
                cancellationToken,
                ("@tenantId", tenantId, DbType.Guid),
                ("@pageResultId", pageResultId, DbType.Guid));

            for (var index = 0; index < analysis.Headings.Count; index++)
            {
                var heading = analysis.Headings[index];
                await ExecuteInTransactionAsync(connection, transaction, """
                    INSERT dbo.crawl_page_headings
                        (id, tenant_id, page_result_id, position, level, heading_text)
                    VALUES (@id, @tenantId, @pageResultId, @position, @level, @text);
                    """,
                    cancellationToken,
                    ("@id", Guid.NewGuid(), DbType.Guid),
                    ("@tenantId", tenantId, DbType.Guid),
                    ("@pageResultId", pageResultId, DbType.Guid),
                    ("@position", index, DbType.Int32),
                    ("@level", Limit(heading.Level, 2), DbType.String),
                    ("@text", heading.Text, DbType.String));
            }

            for (var index = 0; index < analysis.Links.Count; index++)
            {
                var link = analysis.Links[index];
                await ExecuteInTransactionAsync(connection, transaction, """
                    INSERT dbo.crawl_page_links
                        (id, tenant_id, page_result_id, position, url, anchor_text, rel, is_internal, is_nofollow)
                    VALUES (@id, @tenantId, @pageResultId, @position, @url, @text, @rel, @internal, @nofollow);
                    """,
                    cancellationToken,
                    ("@id", Guid.NewGuid(), DbType.Guid),
                    ("@tenantId", tenantId, DbType.Guid),
                    ("@pageResultId", pageResultId, DbType.Guid),
                    ("@position", index, DbType.Int32),
                    ("@url", Limit(link.Url, 2048), DbType.String),
                    ("@text", link.Text, DbType.String),
                    ("@rel", Limit(link.Rel, 500), DbType.String),
                    ("@internal", link.IsInternal, DbType.Boolean),
                    ("@nofollow", link.IsNoFollow, DbType.Boolean));
            }

            for (var index = 0; index < analysis.Images.Count; index++)
            {
                var image = analysis.Images[index];
                await ExecuteInTransactionAsync(connection, transaction, """
                    INSERT dbo.crawl_page_images
                        (id, tenant_id, page_result_id, position, url, alt_text, has_alt_attribute)
                    VALUES (@id, @tenantId, @pageResultId, @position, @url, @alt, @hasAlt);
                    """,
                    cancellationToken,
                    ("@id", Guid.NewGuid(), DbType.Guid),
                    ("@tenantId", tenantId, DbType.Guid),
                    ("@pageResultId", pageResultId, DbType.Guid),
                    ("@position", index, DbType.Int32),
                    ("@url", Limit(image.Url, 2048), DbType.String),
                    ("@alt", image.Alt, DbType.String),
                    ("@hasAlt", image.HasAltAttribute, DbType.Boolean));
            }

            for (var index = 0; index < analysis.AlternateLanguages.Count; index++)
            {
                var alternate = analysis.AlternateLanguages[index];
                await ExecuteInTransactionAsync(connection, transaction, """
                    INSERT dbo.crawl_page_alternate_languages
                        (id, tenant_id, page_result_id, position, language, url)
                    VALUES (@id, @tenantId, @pageResultId, @position, @language, @url);
                    """,
                    cancellationToken,
                    ("@id", Guid.NewGuid(), DbType.Guid),
                    ("@tenantId", tenantId, DbType.Guid),
                    ("@pageResultId", pageResultId, DbType.Guid),
                    ("@position", index, DbType.Int32),
                    ("@language", Limit(alternate.Language, 32), DbType.String),
                    ("@url", Limit(alternate.Url, 2048), DbType.String));
            }

            for (var index = 0; index < analysis.StructuredData.Count; index++)
            {
                var structured = analysis.StructuredData[index];
                await ExecuteInTransactionAsync(connection, transaction, """
                    INSERT dbo.crawl_page_structured_data
                        (id, tenant_id, page_result_id, position, json_ld, types_json)
                    VALUES (@id, @tenantId, @pageResultId, @position, @jsonLd, @typesJson);
                    """,
                    cancellationToken,
                    ("@id", Guid.NewGuid(), DbType.Guid),
                    ("@tenantId", tenantId, DbType.Guid),
                    ("@pageResultId", pageResultId, DbType.Guid),
                    ("@position", index, DbType.Int32),
                    ("@jsonLd", structured.Json, DbType.String),
                    ("@typesJson", JsonSerializer.Serialize(structured.Types), DbType.String));
            }

            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task EnqueueSitemapUrlsAsync(
        AppDbContext db,
        Guid tenantId,
        ClaimedCrawl item,
        SitemapDiscoveryResult sitemapResult,
        RobotsPolicy robotsPolicy,
        CancellationToken cancellationToken)
    {
        if (_options.MaxDepth < 1 || sitemapResult.Urls.Count == 0)
            return;

        await WithTenantConnectionAsync(
            db,
            tenantId,
            async connection =>
            {
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                try
                {
                    var ownsLease = await ScalarInTransactionAsync(
                        connection,
                        transaction,
                        """
                        SELECT CASE WHEN EXISTS
                        (
                            SELECT 1
                            FROM dbo.crawl_queue WITH (UPDLOCK, HOLDLOCK)
                            WHERE id = @id
                              AND tenant_id = @tenantId
                              AND status = N'leased'
                              AND lease_token = @leaseToken
                              AND lease_expires_at > SYSUTCDATETIME()
                        ) THEN 1 ELSE 0 END;
                        """,
                        cancellationToken,
                        ("@id", item.Id, DbType.Guid),
                        ("@tenantId", tenantId, DbType.Guid),
                        ("@leaseToken", item.LeaseToken, DbType.String));

                    if (Convert.ToInt32(ownsLease) != 1)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        logger.LogWarning(
                            "Lease expired before sitemap URLs could be enqueued for crawl item {QueueId}.",
                            item.Id);
                        return true;
                    }

                    await EnqueueDiscoveredUrlsAsync(
                        connection,
                        transaction,
                        tenantId,
                        item,
                        sitemapResult.Urls.Select(entry => (entry.Url, entry.SitemapUri)),
                        depth: 1,
                        discoverySource: "sitemap",
                        robotsPolicy,
                        cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return true;
                }
                catch
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    throw;
                }
            },
            cancellationToken);
    }

    private async Task EnqueueDiscoveredLinksAsync(
        System.Data.Common.DbConnection connection,
        System.Data.Common.DbTransaction transaction,
        Guid tenantId,
        ClaimedCrawl item,
        HtmlPageAnalysis analysis,
        RobotsPolicy robotsPolicy,
        CancellationToken cancellationToken)
    {
        if (item.Depth >= _options.MaxDepth)
            return;

        if (analysis.IsNoFollow)
        {
            logger.LogInformation(
                "Outgoing links were not enqueued because page-level nofollow applies to {Url}.",
                analysis.RequestedUrl);
            return;
        }

        var siteOrigin = new Uri(item.Url, UriKind.Absolute);
        var followableLinks = CrawlAdmissionPolicy.GetFollowableLinks(
            analysis, siteOrigin, robotsPolicy, _options.UserAgent);
        var rejectedLinkCount = Math.Max(0, analysis.Links.Count - followableLinks.Count);
        if (rejectedLinkCount > 0)
        {
            logger.LogInformation(
                "Skipped {RejectedLinkCount} outgoing links due to origin, rel=nofollow or robots policy on {Url}.",
                rejectedLinkCount,
                analysis.RequestedUrl);
        }

        await EnqueueDiscoveredUrlsAsync(
            connection,
            transaction,
            tenantId,
            item,
            followableLinks.Select(target => (target, new Uri(analysis.RequestedUrl))),
            item.Depth + 1,
            "html_link",
            robotsPolicy,
            cancellationToken);
    }

    private async Task EnqueueDiscoveredUrlsAsync(
        System.Data.Common.DbConnection connection,
        System.Data.Common.DbTransaction transaction,
        Guid tenantId,
        ClaimedCrawl item,
        IEnumerable<(Uri Url, Uri Source)> discoveredUrls,
        int depth,
        string discoverySource,
        RobotsPolicy robotsPolicy,
        CancellationToken cancellationToken)
    {
        if (depth > _options.MaxDepth)
            return;

        // Serialize frontier expansion per run across worker processes so the
        // per-run page limit is enforced against the latest committed queue size.
        var lockResult = await ScalarInTransactionAsync(
            connection,
            transaction,
            """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = @resource,
                @LockMode = N'Exclusive',
                @LockOwner = N'Transaction',
                @LockTimeout = 10000;
            SELECT @result;
            """,
            cancellationToken,
            ("@resource", $"crawl-run:{tenantId:N}:{item.CrawlRunId:N}", DbType.String));

        if (Convert.ToInt32(lockResult) < 0)
            throw new TimeoutException($"Could not acquire the crawl frontier lock for run {item.CrawlRunId}.");

        var count = await ScalarInTransactionAsync(
            connection,
            transaction,
            """
            SELECT COUNT_BIG(*)
            FROM dbo.crawl_queue
            WHERE tenant_id = @tenantId
              AND site_id = @siteId
              AND crawl_run_id = @crawlRunId;
            """,
            cancellationToken,
            ("@tenantId", tenantId, DbType.Guid),
            ("@siteId", item.SiteId, DbType.Guid),
            ("@crawlRunId", item.CrawlRunId, DbType.Guid));
        var currentCount = Convert.ToInt64(count);
        var siteOrigin = new Uri(item.Url, UriKind.Absolute);

        foreach (var (target, source) in discoveredUrls)
        {
            if (currentCount >= _options.MaxPagesPerSite)
                break;
            if (!CrawlAdmissionPolicy.IsSameOrigin(siteOrigin, target) ||
                !robotsPolicy.IsAllowed(target, _options.UserAgent) ||
                target.AbsoluteUri.Length > 2048 ||
                !string.IsNullOrEmpty(target.UserInfo))
                continue;

            var normalizedUrl = NormalizeUrl(target);
            try
            {
                var inserted = await ExecuteInTransactionAsync(connection, transaction, """
                    INSERT dbo.crawl_queue
                        (id, tenant_id, site_id, crawl_run_id, url, normalized_url, discovered_from_url,
                         discovery_source, depth, status, attempt_count, available_at, created_at)
                    SELECT @id, @tenantId, @siteId, @crawlRunId, @url, @normalizedUrl, @sourceUrl,
                           @discoverySource, @depth, N'pending', 0, SYSUTCDATETIME(), SYSUTCDATETIME()
                    WHERE NOT EXISTS
                    (
                        SELECT 1 FROM dbo.crawl_queue
                        WHERE tenant_id = @tenantId
                          AND site_id = @siteId
                          AND crawl_run_id = @crawlRunId
                          AND normalized_url = @normalizedUrl
                    );
                    """,
                    cancellationToken,
                    ("@id", Guid.NewGuid(), DbType.Guid),
                    ("@tenantId", tenantId, DbType.Guid),
                    ("@siteId", item.SiteId, DbType.Guid),
                    ("@crawlRunId", item.CrawlRunId, DbType.Guid),
                    ("@url", target.AbsoluteUri, DbType.String),
                    ("@normalizedUrl", normalizedUrl, DbType.String),
                    ("@sourceUrl", Limit(NormalizeUrl(source), 2048), DbType.String),
                    ("@discoverySource", discoverySource, DbType.String),
                    ("@depth", depth, DbType.Int32));

                currentCount += inserted;
            }
            catch (SqlException exception) when (exception.Number is 2601 or 2627)
            {
                // Another worker won the race to insert this normalized URL.
            }
        }
    }

    private async Task RecordSkippedAsync(
        AppDbContext db,
        Guid tenantId,
        ClaimedCrawl item,
        string errorCode,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        var safeMessage = errorMessage.Length <= 2000 ? errorMessage : errorMessage[..2000];

        await WithTenantConnectionAsync(
            db,
            tenantId,
            async connection =>
            {
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                await ExecuteInTransactionAsync(connection, transaction, """
                    UPDATE dbo.crawl_queue
                    SET status = N'skipped',
                        lease_token = NULL,
                        lease_expires_at = NULL,
                        last_error_code = @errorCode,
                        last_error_message = @errorMessage,
                        completed_at = SYSUTCDATETIME()
                    WHERE id = @id
                      AND tenant_id = @tenantId
                      AND status = N'leased'
                      AND lease_token = @leaseToken;

                    IF @@ROWCOUNT = 1
                    BEGIN
                        UPDATE dbo.crawl_runs
                        SET status = CASE
                                WHEN EXISTS
                                (
                                    SELECT 1 FROM dbo.crawl_queue
                                    WHERE tenant_id = @tenantId
                                      AND crawl_run_id = @crawlRunId
                                      AND status = N'failed'
                                )
                                THEN CASE
                                    WHEN EXISTS
                                    (
                                        SELECT 1 FROM dbo.crawl_queue
                                        WHERE tenant_id = @tenantId
                                          AND crawl_run_id = @crawlRunId
                                          AND status IN (N'completed', N'skipped')
                                    )
                                    THEN N'completed_with_errors'
                                    ELSE N'failed'
                                END
                                ELSE N'completed'
                            END,
                            completed_at = SYSUTCDATETIME()
                        WHERE id = @crawlRunId
                          AND tenant_id = @tenantId
                          AND site_id = @siteId
                          AND status IN (N'queued', N'running')
                          AND NOT EXISTS
                          (
                              SELECT 1 FROM dbo.crawl_queue
                              WHERE tenant_id = @tenantId
                                AND crawl_run_id = @crawlRunId
                                AND status IN (N'pending', N'leased')
                          );
                    END;
                    """,
                    cancellationToken,
                    ("@errorCode", errorCode, DbType.String),
                    ("@errorMessage", safeMessage, DbType.String),
                    ("@id", item.Id, DbType.Guid),
                    ("@tenantId", tenantId, DbType.Guid),
                    ("@leaseToken", item.LeaseToken, DbType.String),
                    ("@crawlRunId", item.CrawlRunId, DbType.Guid),
                    ("@siteId", item.SiteId, DbType.Guid));
                await transaction.CommitAsync(cancellationToken);
                return true;
            },
            cancellationToken);

        logger.LogInformation(
            "Crawl item {QueueId} skipped by robots policy. Error {ErrorCode}; decision {Decision}.",
            item.Id, errorCode, safeMessage);
    }

    private async Task RecordFailureAsync(
        AppDbContext db,
        Guid tenantId,
        ClaimedCrawl item,
        string errorCode,
        string errorMessage,
        bool retryable,
        CancellationToken cancellationToken)
    {
        var shouldRetry = retryable && item.AttemptCount < _options.MaxAttempts;
        var delaySeconds = Math.Min(900,
            5 * Math.Pow(2, Math.Max(0, item.AttemptCount - 1)));
        var safeMessage = errorMessage.Length <= 2000 ? errorMessage : errorMessage[..2000];

        await WithTenantConnectionAsync(
            db,
            tenantId,
            async connection =>
            {
                await using var failureTransaction = await connection.BeginTransactionAsync(cancellationToken);
                await ExecuteInTransactionAsync(connection, failureTransaction, """
                    UPDATE dbo.crawl_queue
                    SET status = @status,
                        available_at = CASE WHEN @retry = 1
                            THEN DATEADD(SECOND, @delaySeconds, SYSUTCDATETIME())
                            ELSE available_at END,
                        lease_token = NULL,
                        lease_expires_at = NULL,
                        last_error_code = @errorCode,
                        last_error_message = @errorMessage,
                        completed_at = CASE WHEN @retry = 0 THEN SYSUTCDATETIME() ELSE NULL END
                    WHERE id = @id
                      AND tenant_id = @tenantId
                      AND status = N'leased'
                      AND lease_token = @leaseToken;

                    IF @@ROWCOUNT = 1 AND @retry = 0
                    BEGIN
                        UPDATE dbo.crawl_runs
                        SET status = CASE
                                WHEN EXISTS
                                (
                                    SELECT 1 FROM dbo.crawl_queue
                                    WHERE tenant_id = @tenantId
                                      AND crawl_run_id = @crawlRunId
                                      AND status = N'failed'
                                )
                                THEN CASE
                                    WHEN EXISTS
                                    (
                                        SELECT 1 FROM dbo.crawl_queue
                                        WHERE tenant_id = @tenantId
                                          AND crawl_run_id = @crawlRunId
                                          AND status IN (N'completed', N'skipped')
                                    )
                                    THEN N'completed_with_errors'
                                    ELSE N'failed'
                                END
                                ELSE N'completed'
                            END,
                            completed_at = SYSUTCDATETIME()
                        WHERE id = @crawlRunId
                          AND tenant_id = @tenantId
                          AND site_id = @siteId
                          AND status IN (N'queued', N'running')
                          AND NOT EXISTS
                          (
                              SELECT 1 FROM dbo.crawl_queue
                              WHERE tenant_id = @tenantId
                                AND crawl_run_id = @crawlRunId
                                AND status IN (N'pending', N'leased')
                          );
                    END;
                    """,
                    cancellationToken,
                    ("@status", shouldRetry ? "pending" : "failed", DbType.String),
                    ("@retry", shouldRetry ? 1 : 0, DbType.Int32),
                    ("@delaySeconds", (int)delaySeconds, DbType.Int32),
                    ("@errorCode", errorCode, DbType.String),
                    ("@errorMessage", safeMessage, DbType.String),
                    ("@id", item.Id, DbType.Guid),
                    ("@tenantId", tenantId, DbType.Guid),
                    ("@leaseToken", item.LeaseToken, DbType.String),
                    ("@crawlRunId", item.CrawlRunId, DbType.Guid),
                    ("@siteId", item.SiteId, DbType.Guid));
                await failureTransaction.CommitAsync(cancellationToken);
                return true;
            },
            cancellationToken);

        logger.LogWarning(
            "Crawl item {QueueId} {Outcome}. Error {ErrorCode}; attempt {Attempt}/{MaxAttempts}.",
            item.Id, shouldRetry ? "scheduled for retry" : "marked failed",
            errorCode, item.AttemptCount, _options.MaxAttempts);
    }

    private static bool IsRetryable(HttpStatusCode? status, string? errorCode)
    {
        if (status.HasValue && ((int)status.Value == 429 || (int)status.Value >= 500))
            return true;
        if (status.HasValue && (int)status.Value >= 400)
            return false;

        return errorCode is not ("INVALID_URL" or "UNSUPPORTED_URL" or
            "NON_PUBLIC_HOST" or "NON_PUBLIC_ADDRESS" or "NON_PUBLIC_DNS_ANSWER" or
            "PORT_NOT_ALLOWED" or "UNSUPPORTED_CONTENT_TYPE" or "ROBOTS_DISALLOWED");
    }

    private static async Task<T> WithTenantConnectionAsync<T>(
        AppDbContext db,
        Guid tenantId,
        Func<System.Data.Common.DbConnection, Task<T>> action,
        CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        var contextMayBeSet = false;
        try
        {
            contextMayBeSet = true;
            await DatabaseTenantSecurity.SetTenantAsync(db, tenantId, cancellationToken);
            return await action(db.Database.GetDbConnection());
        }
        finally
        {
            try
            {
                if (contextMayBeSet)
                    await DatabaseTenantSecurity.ClearTenantAsync(db, CancellationToken.None);
            }
            catch
            {
                if (db.Database.GetDbConnection() is SqlConnection sqlConnection)
                    SqlConnection.ClearPool(sqlConnection);
                throw;
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }
    }


    private static async Task<object?> ScalarInTransactionAsync(
        System.Data.Common.DbConnection connection,
        System.Data.Common.DbTransaction transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value, DbType Type)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var parameter in parameters)
            AddParameter(command, parameter.Name, parameter.Value, parameter.Type);
        return await command.ExecuteScalarAsync(cancellationToken);
    }

    private static async Task<int> ExecuteInTransactionAsync(
        System.Data.Common.DbConnection connection,
        System.Data.Common.DbTransaction transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value, DbType Type)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var parameter in parameters)
            AddParameter(command, parameter.Name, parameter.Value, parameter.Type);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<object?> ScalarAsync(
        System.Data.Common.DbConnection connection,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value, DbType Type)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var parameter in parameters)
            AddParameter(command, parameter.Name, parameter.Value, parameter.Type);
        return await command.ExecuteScalarAsync(cancellationToken);
    }

    private static async Task<int> ExecuteAsync(
        System.Data.Common.DbConnection connection,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value, DbType Type)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var parameter in parameters)
            AddParameter(command, parameter.Name, parameter.Value, parameter.Type);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void AddParameter(
        System.Data.Common.DbCommand command,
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

    private static string Limit(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private static string NormalizeUrl(Uri uri)
    {
        var builder = new UriBuilder(uri) { Fragment = string.Empty };
        if ((builder.Scheme == Uri.UriSchemeHttp && builder.Port == 80) ||
            (builder.Scheme == Uri.UriSchemeHttps && builder.Port == 443))
            builder.Port = -1;
        return builder.Uri.AbsoluteUri;
    }

    private sealed record ClaimedCrawl(
        Guid Id,
        Guid SiteId,
        Guid CrawlRunId,
        string Url,
        int Depth,
        int AttemptCount,
        string LeaseToken,
        string DiscoverySource);
}
