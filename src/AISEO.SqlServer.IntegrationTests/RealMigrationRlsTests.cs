using AISEO.Api.Controllers;
using AISEO.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Xunit;

namespace AISEO.SqlServer.IntegrationTests;

public sealed class RealMigrationRlsTests
{
    private sealed class SqlServerFactAttribute : FactAttribute
    {
        public SqlServerFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AISEO_TEST_SQLSERVER")))
                Skip = "Set AISEO_TEST_SQLSERVER to a disposable SQL Server instance to run this integration test.";
        }
    }

    [SqlServerFact]
    public async Task RealEfMigrations_InstallRls_AndEnforceTenantIsolation()
    {
        var configured = Environment.GetEnvironmentVariable("AISEO_TEST_SQLSERVER")!;
        var databaseName = $"AISEO_RealRls_{Guid.NewGuid():N}";
        var masterBuilder = new SqlConnectionStringBuilder(configured)
        {
            InitialCatalog = "master",
            Encrypt = true,
            TrustServerCertificate = true
        };

        await using (var master = new SqlConnection(masterBuilder.ConnectionString))
        {
            await master.OpenAsync();
            await ExecuteAsync(master, $"CREATE DATABASE [{databaseName}];");
        }

        var databaseBuilder = new SqlConnectionStringBuilder(masterBuilder.ConnectionString)
        {
            InitialCatalog = databaseName,
            Pooling = true
        };
        var databaseConnectionString = databaseBuilder.ConnectionString;

        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlServer(databaseConnectionString)
                .Options;

            // This is the production EF migration path. Do not create the RLS
            // function or policy in this test: the migrations must do that.
            await using (var db = new AppDbContext(options, new TenantContext()))
            {
                await db.Database.MigrateAsync("20261124180000_AddSeoScoringResults");
            }

            await using var connection = new SqlConnection(databaseConnectionString);
            await connection.OpenAsync();

            Assert.Equal(1, await ScalarIntAsync(connection, """
                SELECT COUNT(*)
                FROM sys.security_policies
                WHERE name = N'TenantIsolationPolicy' AND is_enabled = 1;
                """));

            Assert.Equal(45, await ScalarIntAsync(connection, """
                SELECT COUNT(*)
                FROM sys.security_predicates AS p
                INNER JOIN sys.security_policies AS sp
                    ON sp.object_id = p.object_id
                WHERE sp.name = N'TenantIsolationPolicy';
                """));

            Assert.Equal(9, await ScalarIntAsync(connection, """
                SELECT COUNT(DISTINCT p.target_object_id)
                FROM sys.security_predicates AS p
                INNER JOIN sys.security_policies AS sp
                    ON sp.object_id = p.object_id
                WHERE sp.name = N'TenantIsolationPolicy';
                """));

            Assert.Equal(4, await ScalarIntAsync(connection, """
                SELECT COUNT(*)
                FROM sys.columns
                WHERE object_id = OBJECT_ID(N'dbo.crawl_page_results')
                  AND name IN
                  (
                      N'seo_score',
                      N'seo_coverage_percent',
                      N'seo_scoring_version',
                      N'seo_score_json'
                  );
                """));

            var tenantA = Guid.NewGuid();
            var tenantB = Guid.NewGuid();
            var siteA = Guid.NewGuid();
            var siteB = Guid.NewGuid();

            await using (var seedTenants = connection.CreateCommand())
            {
                seedTenants.CommandText = """
                    INSERT dbo.tenants
                        (id, parent_tenant_id, tenant_type, name, slug, status, locale, timezone, settings, created_at)
                    VALUES
                        (@tenantA, NULL, N'customer', N'Tenant A', @slugA, N'active', N'en-US', N'UTC', N'{}', SYSUTCDATETIME()),
                        (@tenantB, NULL, N'customer', N'Tenant B', @slugB, N'active', N'en-US', N'UTC', N'{}', SYSUTCDATETIME());
                    """;
                seedTenants.Parameters.AddWithValue("@tenantA", tenantA);
                seedTenants.Parameters.AddWithValue("@tenantB", tenantB);
                seedTenants.Parameters.AddWithValue("@slugA", $"tenant-a-{tenantA:N}");
                seedTenants.Parameters.AddWithValue("@slugB", $"tenant-b-{tenantB:N}");
                await seedTenants.ExecuteNonQueryAsync();
            }

            await SetTenantAsync(connection, tenantA);
            var queueA = await InsertTenantDataAsync(connection, tenantA, siteA, "a");
            var pageResultA = await InsertPageResultAsync(connection, tenantA, siteA, queueA, "a");
            await InsertNormalizedPageDataAsync(connection, tenantA, pageResultA, "a");

            await SetTenantAsync(connection, tenantB);
            var queueB = await InsertTenantDataAsync(connection, tenantB, siteB, "b");
            await SetQueueLeasedAsync(connection, queueB);
            var pageResultB = await InsertPageResultAsync(connection, tenantB, siteB, queueB, "b");
            await InsertNormalizedPageDataAsync(connection, tenantB, pageResultB, "b");

            // Apply the new history migration only after legacy queue and page
            // rows exist. This verifies that the migration preserves them by
            // assigning one baseline run per site.
            await using (var db = new AppDbContext(options, new TenantContext()))
            {
                await db.Database.MigrateAsync();
            }

            Assert.Equal(50, await ScalarIntAsync(connection, """
                SELECT COUNT(*)
                FROM sys.security_predicates AS p
                INNER JOIN sys.security_policies AS sp
                    ON sp.object_id = p.object_id
                WHERE sp.name = N'TenantIsolationPolicy';
                """));

            Assert.Equal(10, await ScalarIntAsync(connection, """
                SELECT COUNT(DISTINCT p.target_object_id)
                FROM sys.security_predicates AS p
                INNER JOIN sys.security_policies AS sp
                    ON sp.object_id = p.object_id
                WHERE sp.name = N'TenantIsolationPolicy';
                """));
            Assert.Equal(0, await ScalarIntAsync(connection, """
                SELECT COUNT(*)
                FROM sys.columns
                WHERE object_id = OBJECT_ID(N'dbo.crawl_queue')
                  AND name = N'crawl_run_id'
                  AND is_nullable = 1;
                """));

            await SetTenantAsync(connection, tenantA);
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.sites;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.licenses;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_queue;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_runs;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_queue WHERE crawl_run_id IS NOT NULL;"));
            Assert.Equal("queued", await ScalarStringAsync(connection, "SELECT status FROM dbo.crawl_runs;"));
            var runA = await ScalarGuidAsync(connection, "SELECT id FROM dbo.crawl_runs;");
            Assert.NotNull(runA);
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_results;"));
            Assert.Equal(87.50m, await ScalarDecimalAsync(connection, "SELECT seo_score FROM dbo.crawl_page_results;"));
            Assert.Equal(70, await ScalarIntAsync(connection, "SELECT seo_coverage_percent FROM dbo.crawl_page_results;"));
            Assert.Equal("1.0.0", await ScalarStringAsync(connection, "SELECT seo_scoring_version FROM dbo.crawl_page_results;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_headings;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_links;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_images;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_alternate_languages;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_structured_data;"));

            await SetTenantAsync(connection, tenantB);
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_runs;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_queue WHERE crawl_run_id IS NOT NULL;"));
            Assert.Equal("running", await ScalarStringAsync(connection, "SELECT status FROM dbo.crawl_runs;"));
            var runB = await ScalarGuidAsync(connection, "SELECT id FROM dbo.crawl_runs;");
            Assert.NotNull(runB);
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_results;"));
            Assert.Equal(87.50m, await ScalarDecimalAsync(connection, "SELECT seo_score FROM dbo.crawl_page_results;"));
            Assert.Equal(70, await ScalarIntAsync(connection, "SELECT seo_coverage_percent FROM dbo.crawl_page_results;"));
            Assert.Equal("1.0.0", await ScalarStringAsync(connection, "SELECT seo_scoring_version FROM dbo.crawl_page_results;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_headings;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_links;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_images;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_alternate_languages;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_structured_data;"));
            await SetTenantAsync(connection, tenantA);

            await using (var missingRunQueueInsert = connection.CreateCommand())
            {
                missingRunQueueInsert.CommandText = """
                    INSERT dbo.crawl_queue
                        (id, tenant_id, site_id, url, normalized_url, depth, status, attempt_count, available_at, created_at)
                    VALUES
                        (@id, @tenantA, @siteA, N'https://missing-run.example/', N'https://missing-run.example/', 0, N'pending', 0, SYSUTCDATETIME(), SYSUTCDATETIME());
                    """;
                missingRunQueueInsert.Parameters.AddWithValue("@id", Guid.NewGuid());
                missingRunQueueInsert.Parameters.AddWithValue("@tenantA", tenantA);
                missingRunQueueInsert.Parameters.AddWithValue("@siteA", siteA);
                await Assert.ThrowsAsync<SqlException>(() => missingRunQueueInsert.ExecuteNonQueryAsync());
            }

            await using (var crossTenantRunInsert = connection.CreateCommand())
            {
                crossTenantRunInsert.CommandText = """
                    INSERT dbo.crawl_runs
                        (id, tenant_id, site_id, status, created_at)
                    VALUES
                        (@id, @tenantB, @siteB, N'completed', SYSUTCDATETIME());
                    """;
                crossTenantRunInsert.Parameters.AddWithValue("@id", Guid.NewGuid());
                crossTenantRunInsert.Parameters.AddWithValue("@tenantB", tenantB);
                crossTenantRunInsert.Parameters.AddWithValue("@siteB", siteB);
                await Assert.ThrowsAsync<SqlException>(() => crossTenantRunInsert.ExecuteNonQueryAsync());
            }

            await using (var duplicateActiveRunInsert = connection.CreateCommand())
            {
                duplicateActiveRunInsert.CommandText = """
                    INSERT dbo.crawl_runs
                        (id, tenant_id, site_id, status, created_at)
                    VALUES
                        (@id, @tenantA, @siteA, N'running', SYSUTCDATETIME());
                    """;
                duplicateActiveRunInsert.Parameters.AddWithValue("@id", Guid.NewGuid());
                duplicateActiveRunInsert.Parameters.AddWithValue("@tenantA", tenantA);
                duplicateActiveRunInsert.Parameters.AddWithValue("@siteA", siteA);
                await Assert.ThrowsAsync<SqlException>(() => duplicateActiveRunInsert.ExecuteNonQueryAsync());
            }

            await using (var crossTenantRunUpdate = connection.CreateCommand())
            {
                // The old row belongs to the current tenant and the new composite
                // site ownership is valid, so the AFTER UPDATE RLS block predicate
                // is what must reject this ownership transfer.
                crossTenantRunUpdate.CommandText = """
                    UPDATE dbo.crawl_runs
                    SET tenant_id = @tenantB,
                        site_id = @siteB,
                        status = N'completed'
                    WHERE id = @runA;
                    """;
                crossTenantRunUpdate.Parameters.AddWithValue("@tenantB", tenantB);
                crossTenantRunUpdate.Parameters.AddWithValue("@siteB", siteB);
                crossTenantRunUpdate.Parameters.AddWithValue("@runA", runA!.Value);
                await Assert.ThrowsAsync<SqlException>(() => crossTenantRunUpdate.ExecuteNonQueryAsync());
            }

            await using (var crossTenantHeadingInsert = connection.CreateCommand())
            {
                crossTenantHeadingInsert.CommandText = """
                    INSERT dbo.crawl_page_headings
                        (id, tenant_id, page_result_id, position, level, heading_text)
                    VALUES
                        (@id, @tenantB, @pageResultB, 0, N'H1', N'blocked');
                    """;
                crossTenantHeadingInsert.Parameters.AddWithValue("@id", Guid.NewGuid());
                crossTenantHeadingInsert.Parameters.AddWithValue("@tenantB", tenantB);
                crossTenantHeadingInsert.Parameters.AddWithValue("@pageResultB", pageResultB);
                await Assert.ThrowsAsync<SqlException>(() => crossTenantHeadingInsert.ExecuteNonQueryAsync());
            }

            await using (var crossTenantResultInsert = connection.CreateCommand())
            {
                crossTenantResultInsert.CommandText = """
                    INSERT dbo.crawl_page_results
                    (
                        id, tenant_id, site_id, crawl_queue_id, requested_url, final_url,
                        http_status, content_type, title, meta_description, canonical_url,
                        robots, language, word_count, h1_count, h2_count,
                        internal_link_count, external_link_count, images_missing_alt_count,
                        analysis_json, crawled_at
                    )
                    VALUES
                    (
                        @id, @tenantB, @siteB, @queueB, N'https://b.example/', N'https://b.example/',
                        200, N'text/html', N'blocked', N'', N'https://b.example/',
                        N'', N'en', 1, 1, 0, 0, 0, 0, N'{}', SYSUTCDATETIME()
                    );
                    """;
                crossTenantResultInsert.Parameters.AddWithValue("@id", Guid.NewGuid());
                crossTenantResultInsert.Parameters.AddWithValue("@tenantB", tenantB);
                crossTenantResultInsert.Parameters.AddWithValue("@siteB", siteB);
                crossTenantResultInsert.Parameters.AddWithValue("@queueB", queueB);
                await Assert.ThrowsAsync<SqlException>(() => crossTenantResultInsert.ExecuteNonQueryAsync());
            }

            await using (var crossTenantInsert = connection.CreateCommand())
            {
                crossTenantInsert.CommandText = """
                    INSERT dbo.crawl_queue
                        (id, tenant_id, site_id, crawl_run_id, url, normalized_url, depth, status, attempt_count, available_at, created_at)
                    VALUES
                        (@id, @tenantB, @siteA, @runB, N'https://blocked.example/', N'https://blocked.example/', 0, N'pending', 0, SYSUTCDATETIME(), SYSUTCDATETIME());
                    """;
                crossTenantInsert.Parameters.AddWithValue("@id", Guid.NewGuid());
                crossTenantInsert.Parameters.AddWithValue("@tenantB", tenantB);
                crossTenantInsert.Parameters.AddWithValue("@siteA", siteB);
                crossTenantInsert.Parameters.AddWithValue("@runB", runB!.Value);
                await Assert.ThrowsAsync<SqlException>(() => crossTenantInsert.ExecuteNonQueryAsync());
            }

            await using (var ownershipChange = connection.CreateCommand())
            {
                ownershipChange.CommandText = """
                    UPDATE dbo.sites
                    SET tenant_id = @tenantB
                    WHERE id = @siteA;
                    """;
                ownershipChange.Parameters.AddWithValue("@tenantB", tenantB);
                ownershipChange.Parameters.AddWithValue("@siteA", siteA);
                await Assert.ThrowsAsync<SqlException>(() => ownershipChange.ExecuteNonQueryAsync());
            }

            var nextRunId = Guid.NewGuid();
            var repeatedUrlQueueId = Guid.NewGuid();
            await using (var repeatedRunInsert = connection.CreateCommand())
            {
                repeatedRunInsert.CommandText = """
                    INSERT dbo.crawl_runs
                        (id, tenant_id, site_id, status, created_at)
                    VALUES
                        (@runId, @tenantA, @siteA, N'completed', SYSUTCDATETIME());

                    INSERT dbo.crawl_queue
                        (id, tenant_id, site_id, crawl_run_id, url, normalized_url,
                         depth, status, attempt_count, available_at, created_at)
                    VALUES
                        (@queueId, @tenantA, @siteA, @runId,
                         N'https://a.example/', N'https://a.example/',
                         0, N'completed', 1, SYSUTCDATETIME(), SYSUTCDATETIME());
                    """;
                repeatedRunInsert.Parameters.AddWithValue("@runId", nextRunId);
                repeatedRunInsert.Parameters.AddWithValue("@queueId", repeatedUrlQueueId);
                repeatedRunInsert.Parameters.AddWithValue("@tenantA", tenantA);
                repeatedRunInsert.Parameters.AddWithValue("@siteA", siteA);
                await repeatedRunInsert.ExecuteNonQueryAsync();
            }

            await using (var repeatedUrlCount = connection.CreateCommand())
            {
                repeatedUrlCount.CommandText = """
                    SELECT COUNT(DISTINCT crawl_run_id)
                    FROM dbo.crawl_queue
                    WHERE tenant_id = @tenantA
                      AND site_id = @siteA
                      AND normalized_url = N'https://a.example/';
                    """;
                repeatedUrlCount.Parameters.AddWithValue("@tenantA", tenantA);
                repeatedUrlCount.Parameters.AddWithValue("@siteA", siteA);
                Assert.Equal(2, Convert.ToInt32(await repeatedUrlCount.ExecuteScalarAsync()));
            }

            // The comparison endpoint matches successful page results by normalized URL.
            var repeatedPageResultId = await InsertPageResultAsync(
                connection, tenantA, siteA, repeatedUrlQueueId, "a");
            await using (var updateRepeatedScore = connection.CreateCommand())
            {
                updateRepeatedScore.CommandText = """
                    UPDATE dbo.crawl_page_results
                    SET seo_score = 92.50,
                        seo_coverage_percent = 90,
                        seo_score_json = N'{"overallScore":92.5,"coveragePercent":90,"scoringVersion":"1.0.0","categories":[],"issues":[{"code":"META_DESCRIPTION_MISSING","category":1,"severity":2,"message":"Missing meta description","recommendation":"Add a meta description.","evidence":"No meta description tag"},{"code":"H1_MISSING","category":3,"severity":2,"message":"Missing H1","recommendation":"Add one H1.","evidence":"No H1"}]}'
                    WHERE id = @pageResultId AND tenant_id = @tenantA;
                    """;
                updateRepeatedScore.Parameters.AddWithValue("@pageResultId", repeatedPageResultId);
                updateRepeatedScore.Parameters.AddWithValue("@tenantA", tenantA);
                Assert.Equal(1, await updateRepeatedScore.ExecuteNonQueryAsync());
            }

            await using (var updateBaselineIssues = connection.CreateCommand())
            {
                updateBaselineIssues.CommandText = """
                    UPDATE dbo.crawl_page_results
                    SET seo_score_json = N'{"overallScore":87.5,"coveragePercent":70,"scoringVersion":"1.0.0","categories":[],"issues":[{"code":"TITLE_MISSING","category":1,"severity":3,"message":"Missing title","recommendation":"Add a descriptive title.","evidence":null},{"code":"META_DESCRIPTION_MISSING","category":1,"severity":2,"message":"Missing meta description","recommendation":"Add a meta description.","evidence":"No meta description tag"}]}'
                    WHERE id = @pageResultId AND tenant_id = @tenantA;
                    """;
                updateBaselineIssues.Parameters.AddWithValue("@pageResultId", pageResultA);
                updateBaselineIssues.Parameters.AddWithValue("@tenantA", tenantA);
                Assert.Equal(1, await updateBaselineIssues.ExecuteNonQueryAsync());
            }

            var comparisonTenantContext = new TenantContext();
            comparisonTenantContext.Set(tenantA);
            var comparisonOptions = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlServer(connection)
                .Options;
            await using (var comparisonDb = new AppDbContext(comparisonOptions, comparisonTenantContext))
            {
                var controller = new CrawlRunsController(comparisonDb, comparisonTenantContext);
                var historyAction = await controller.List(siteA, 1, 50, CancellationToken.None);
                var historyOk = Assert.IsType<OkObjectResult>(historyAction);
                var historyPayload = JsonSerializer.SerializeToElement(
                    historyOk.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                var historyItems = historyPayload.GetProperty("data").GetProperty("items");
                var baselineHistory = historyItems.EnumerateArray().Single(item =>
                    item.GetProperty("id").GetGuid() == runA.Value);
                var latestHistory = historyItems.EnumerateArray().Single(item =>
                    item.GetProperty("id").GetGuid() == nextRunId);

                // A migrated legacy queue may remain pending while its persisted page result is valid.
                // Run-level averages must therefore use page-result rows, not the queue status.
                Assert.Equal(87.50m, baselineHistory.GetProperty("averageSeoScore").GetDecimal());
                Assert.Equal(70m, baselineHistory.GetProperty("averageCoveragePercent").GetDecimal());
                Assert.Equal(92.50m, latestHistory.GetProperty("averageSeoScore").GetDecimal());
                Assert.Equal(90m, latestHistory.GetProperty("averageCoveragePercent").GetDecimal());

                var action = await controller.Compare(
                    siteA, runA!.Value, nextRunId, 1, 50, CancellationToken.None);
                var ok = Assert.IsType<OkObjectResult>(action);
                var payload = JsonSerializer.SerializeToElement(
                    ok.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                var summary = payload.GetProperty("data").GetProperty("summary");

                Assert.Equal(1, summary.GetProperty("matchedPages").GetInt64());
                Assert.Equal(1, summary.GetProperty("improvedPages").GetInt64());
                Assert.Equal(5m, summary.GetProperty("averageSeoScoreDelta").GetDecimal());

                var comparedItems = payload.GetProperty("data").GetProperty("items");
                Assert.Single(comparedItems.EnumerateArray());
                Assert.Equal("improved", comparedItems[0].GetProperty("changeType").GetString());
                Assert.Equal(5m, comparedItems[0].GetProperty("scoreDelta").GetDecimal());

                var issueChanges = payload.GetProperty("data").GetProperty("issueChanges")
                    .EnumerateArray().ToArray();
                Assert.Equal(3, issueChanges.Length);

                var resolvedIssue = issueChanges.Single(issue =>
                    issue.GetProperty("code").GetString() == "TITLE_MISSING");
                Assert.Equal("resolved", resolvedIssue.GetProperty("changeType").GetString());
                Assert.Equal(1, resolvedIssue.GetProperty("fromAffectedPages").GetInt64());
                Assert.Equal(0, resolvedIssue.GetProperty("toAffectedPages").GetInt64());
                Assert.Equal(1, resolvedIssue.GetProperty("resolvedPageOccurrences").GetInt64());

                var newIssue = issueChanges.Single(issue =>
                    issue.GetProperty("code").GetString() == "H1_MISSING");
                Assert.Equal("new", newIssue.GetProperty("changeType").GetString());
                Assert.Equal(0, newIssue.GetProperty("fromAffectedPages").GetInt64());
                Assert.Equal(1, newIssue.GetProperty("toAffectedPages").GetInt64());
                Assert.Equal(1, newIssue.GetProperty("addedPageOccurrences").GetInt64());

                var unchangedIssue = issueChanges.Single(issue =>
                    issue.GetProperty("code").GetString() == "META_DESCRIPTION_MISSING");
                Assert.Equal("unchanged", unchangedIssue.GetProperty("changeType").GetString());
                Assert.Equal(1, unchangedIssue.GetProperty("fromAffectedPages").GetInt64());
                Assert.Equal(1, unchangedIssue.GetProperty("toAffectedPages").GetInt64());
                Assert.Equal(0, unchangedIssue.GetProperty("addedPageOccurrences").GetInt64());
                Assert.Equal(0, unchangedIssue.GetProperty("resolvedPageOccurrences").GetInt64());

                var crossTenantAction = await controller.Compare(
                    siteA, runA.Value, runB!.Value, 1, 50, CancellationToken.None);
                Assert.IsType<NotFoundObjectResult>(crossTenantAction);

                var issuesController = new CrawlIssuesController(comparisonDb, comparisonTenantContext);
                var inventoryAction = await issuesController.List(
                    siteA, nextRunId, 1, 50, null, null, null, CancellationToken.None);
                var inventoryOk = Assert.IsType<OkObjectResult>(inventoryAction);
                var inventoryPayload = JsonSerializer.SerializeToElement(
                    inventoryOk.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                var inventoryData = inventoryPayload.GetProperty("data");
                var inventorySummary = inventoryData.GetProperty("summary");

                Assert.Equal(2, inventorySummary.GetProperty("issueOccurrences").GetInt64());
                Assert.Equal(2, inventorySummary.GetProperty("distinctIssueTypes").GetInt64());
                Assert.Equal(1, inventorySummary.GetProperty("affectedPages").GetInt64());
                Assert.Equal(2, inventoryData.GetProperty("items").GetArrayLength());

                var filteredInventoryAction = await issuesController.List(
                    siteA, nextRunId, 1, 50, 2, 3, "H1_MISSING", CancellationToken.None);
                var filteredInventoryOk = Assert.IsType<OkObjectResult>(filteredInventoryAction);
                var filteredInventory = JsonSerializer.SerializeToElement(
                    filteredInventoryOk.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                var filteredItems = filteredInventory.GetProperty("data").GetProperty("items");
                Assert.Single(filteredItems.EnumerateArray());
                Assert.Equal("H1_MISSING", filteredItems[0].GetProperty("code").GetString());

                var secondInventoryPageAction = await issuesController.List(
                    siteA, nextRunId, 2, 1, null, null, null, CancellationToken.None);
                var secondInventoryOk = Assert.IsType<OkObjectResult>(secondInventoryPageAction);
                var secondInventory = JsonSerializer.SerializeToElement(
                    secondInventoryOk.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                Assert.Equal(2, secondInventory.GetProperty("data").GetProperty("totalPages").GetInt64());
                Assert.Single(secondInventory.GetProperty("data").GetProperty("items").EnumerateArray());

                var invalidSeverityAction = await issuesController.List(
                    siteA, nextRunId, 1, 50, 5, null, null, CancellationToken.None);
                Assert.IsType<BadRequestObjectResult>(invalidSeverityAction);

                var crossTenantInventoryAction = await issuesController.List(
                    siteA, runB.Value, 1, 50, null, null, null, CancellationToken.None);
                Assert.IsType<NotFoundObjectResult>(crossTenantInventoryAction);
            }


            await ClearTenantAsync(connection);
            Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.sites;"));
            Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.licenses;"));
            Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_queue;"));
            Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_runs;"));
            Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_results;"));
            Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_headings;"));
            Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_links;"));
            Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_images;"));
            Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_alternate_languages;"));
            Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_structured_data;"));

            // The migration connection has no ambient tenant context. The downgrade
            // guard must enumerate tenants itself and return its explicit safety error.
            await ClearTenantAsync(connection);
            await using (var blockedDowngradeDb = new AppDbContext(options, new TenantContext()))
            {
                var downgradeException = await Assert.ThrowsAsync<SqlException>(() =>
                    blockedDowngradeDb.Database.MigrateAsync("20261124180000_AddSeoScoringResults"));
                Assert.Equal(51000, downgradeException.Number);
            }

            // The downgrade guard deliberately clears SESSION_CONTEXT before throwing.
            // Restore tenant A so RLS permits this test-only cleanup.
            await SetTenantAsync(connection, tenantA);

            // Remove only the extra test run so the later full downgrade can proceed.
            await using (var repeatedRunCleanup = connection.CreateCommand())
            {
                repeatedRunCleanup.CommandText = """
                    DELETE FROM dbo.crawl_page_results
                    WHERE crawl_queue_id = @queueId AND tenant_id = @tenantA;

                    DELETE FROM dbo.crawl_queue
                    WHERE id = @queueId AND tenant_id = @tenantA;

                    DELETE FROM dbo.crawl_runs
                    WHERE id = @runId AND tenant_id = @tenantA;
                    """;
                repeatedRunCleanup.Parameters.AddWithValue("@queueId", repeatedUrlQueueId);
                repeatedRunCleanup.Parameters.AddWithValue("@runId", nextRunId);
                repeatedRunCleanup.Parameters.AddWithValue("@tenantA", tenantA);
                await repeatedRunCleanup.ExecuteNonQueryAsync();
            }
            await ClearTenantAsync(connection);

            // Verify SqlClient's pooled logical connection reset does not carry
            // a previous request's tenant context to the next borrower.
            await using (var firstBorrower = new SqlConnection(databaseConnectionString))
            {
                await firstBorrower.OpenAsync();
                await SetTenantAsync(firstBorrower, tenantA);
            }

            await using (var secondBorrower = new SqlConnection(databaseConnectionString))
            {
                await secondBorrower.OpenAsync();
                var leakedTenant = await ScalarGuidAsync(
                    secondBorrower,
                    "SELECT TRY_CONVERT(uniqueidentifier, SESSION_CONTEXT(N'tenant_id'));");
                Assert.Null(leakedTenant);
            }

            // Roll back only the normalized child-data migration. The page result
            // table and its five predicates must remain in place.
            await using (var rollbackDb = new AppDbContext(options, new TenantContext()))
            {
                await rollbackDb.Database.MigrateAsync(
                    "20261124150000_AddCrawlPageResults");
            }

            Assert.Equal(0, await ScalarIntAsync(connection, """
                SELECT COUNT(*) FROM sys.tables
                WHERE name IN
                (
                    N'crawl_page_headings', N'crawl_page_links', N'crawl_page_images',
                    N'crawl_page_alternate_languages', N'crawl_page_structured_data'
                ) AND schema_id = SCHEMA_ID(N'dbo');
                """));
            Assert.Equal(1, await ScalarIntAsync(connection, """
                SELECT COUNT(*) FROM sys.tables
                WHERE name = N'crawl_page_results' AND schema_id = SCHEMA_ID(N'dbo');
                """));
            Assert.Equal(20, await ScalarIntAsync(connection, """
                SELECT COUNT(*)
                FROM sys.security_predicates AS p
                INNER JOIN sys.security_policies AS sp
                    ON sp.object_id = p.object_id
                WHERE sp.name = N'TenantIsolationPolicy';
                """));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await using var master = new SqlConnection(masterBuilder.ConnectionString);
            await master.OpenAsync();
            await ExecuteAsync(master,
                $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}];");
        }
    }

    private static async Task<Guid> InsertTenantDataAsync(
        SqlConnection connection,
        Guid tenantId,
        Guid siteId,
        string suffix)
    {
        await using (var site = connection.CreateCommand())
        {
            site.CommandText = """
                INSERT dbo.sites
                    (id, tenant_id, name, canonical_url, normalized_domain, cms_type, status, settings, created_at)
                VALUES
                    (@siteId, @tenantId, @name, @url, @domain, N'unknown', N'active', N'{}', SYSUTCDATETIME());
                """;
            site.Parameters.AddWithValue("@siteId", siteId);
            site.Parameters.AddWithValue("@tenantId", tenantId);
            site.Parameters.AddWithValue("@name", $"Site {suffix}");
            site.Parameters.AddWithValue("@url", $"https://{suffix}.example/");
            site.Parameters.AddWithValue("@domain", $"{suffix}.example");
            await site.ExecuteNonQueryAsync();
        }

        await using (var license = connection.CreateCommand())
        {
            license.CommandText = """
                INSERT dbo.licenses
                    (id, tenant_id, site_id, key_hash, status, max_sites, starts_at, expires_at, created_at)
                VALUES
                    (@id, @tenantId, @siteId, @keyHash, N'active', 1, SYSUTCDATETIME(), NULL, SYSUTCDATETIME());
                """;
            license.Parameters.AddWithValue("@id", Guid.NewGuid());
            license.Parameters.AddWithValue("@tenantId", tenantId);
            license.Parameters.AddWithValue("@siteId", siteId);
            license.Parameters.AddWithValue("@keyHash", $"hash-{Guid.NewGuid():N}");
            await license.ExecuteNonQueryAsync();
        }

        var queueId = Guid.NewGuid();
        await using (var queue = connection.CreateCommand())
        {
            queue.CommandText = """
                INSERT dbo.crawl_queue
                    (id, tenant_id, site_id, url, normalized_url, depth, status, attempt_count, available_at, created_at)
                VALUES
                    (@id, @tenantId, @siteId, @url, @url, 0, N'pending', 0, SYSUTCDATETIME(), SYSUTCDATETIME());
                """;
            queue.Parameters.AddWithValue("@id", queueId);
            queue.Parameters.AddWithValue("@tenantId", tenantId);
            queue.Parameters.AddWithValue("@siteId", siteId);
            queue.Parameters.AddWithValue("@url", $"https://{suffix}.example/");
            await queue.ExecuteNonQueryAsync();
        }

        return queueId;
    }

    private static async Task SetQueueLeasedAsync(SqlConnection connection, Guid queueId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE dbo.crawl_queue
            SET status = N'leased',
                lease_token = N'legacy-lease',
                lease_expires_at = DATEADD(MINUTE, 5, SYSUTCDATETIME()),
                started_at = SYSUTCDATETIME()
            WHERE id = @queueId;
            """;
        command.Parameters.AddWithValue("@queueId", queueId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<Guid> InsertPageResultAsync(
        SqlConnection connection,
        Guid tenantId,
        Guid siteId,
        Guid queueId,
        string suffix)
    {
        var pageResultId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT dbo.crawl_page_results
            (
                id, tenant_id, site_id, crawl_queue_id, requested_url, final_url,
                http_status, content_type, title, meta_description, canonical_url,
                robots, language, word_count, h1_count, h2_count,
                internal_link_count, external_link_count, images_missing_alt_count,
                seo_score, seo_coverage_percent, seo_scoring_version, seo_score_json,
                analysis_json, crawled_at
            )
            VALUES
            (
                @id, @tenantId, @siteId, @queueId, @url, @url,
                200, N'text/html', @title, N'', @url,
                N'', N'en', 10, 1, 2, 3, 1, 0,
                87.50, 70, N'1.0.0',
                N'{"overallScore":87.5,"coveragePercent":70,"scoringVersion":"1.0.0","categories":[],"issues":[]}',
                N'{}', SYSUTCDATETIME()
            );
            """;
        command.Parameters.AddWithValue("@id", pageResultId);
        command.Parameters.AddWithValue("@tenantId", tenantId);
        command.Parameters.AddWithValue("@siteId", siteId);
        command.Parameters.AddWithValue("@queueId", queueId);
        command.Parameters.AddWithValue("@url", $"https://{suffix}.example/");
        command.Parameters.AddWithValue("@title", $"Page {suffix}");
        await command.ExecuteNonQueryAsync();
        return pageResultId;
    }

    private static async Task InsertNormalizedPageDataAsync(
        SqlConnection connection,
        Guid tenantId,
        Guid pageResultId,
        string suffix)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT dbo.crawl_page_headings
                (id, tenant_id, page_result_id, position, level, heading_text)
            VALUES
                (@headingId, @tenantId, @pageResultId, 0, N'H1', @headingText);

            INSERT dbo.crawl_page_links
                (id, tenant_id, page_result_id, position, url, anchor_text, rel, is_internal, is_nofollow)
            VALUES
                (@linkId, @tenantId, @pageResultId, 0, @url, N'Example', N'', 1, 0);

            INSERT dbo.crawl_page_images
                (id, tenant_id, page_result_id, position, url, alt_text, has_alt_attribute)
            VALUES
                (@imageId, @tenantId, @pageResultId, 0, @url, N'Example image', 1);

            INSERT dbo.crawl_page_alternate_languages
                (id, tenant_id, page_result_id, position, language, url)
            VALUES
                (@alternateId, @tenantId, @pageResultId, 0, N'en', @url);

            INSERT dbo.crawl_page_structured_data
                (id, tenant_id, page_result_id, position, json_ld, types_json)
            VALUES
                (@structuredId, @tenantId, @pageResultId, 0, N'{"@type":"WebSite"}', N'["WebSite"]');
            """;
        command.Parameters.AddWithValue("@headingId", Guid.NewGuid());
        command.Parameters.AddWithValue("@linkId", Guid.NewGuid());
        command.Parameters.AddWithValue("@imageId", Guid.NewGuid());
        command.Parameters.AddWithValue("@alternateId", Guid.NewGuid());
        command.Parameters.AddWithValue("@structuredId", Guid.NewGuid());
        command.Parameters.AddWithValue("@tenantId", tenantId);
        command.Parameters.AddWithValue("@pageResultId", pageResultId);
        command.Parameters.AddWithValue("@headingText", $"Heading {suffix}");
        command.Parameters.AddWithValue("@url", $"https://{suffix}.example/resource");
        await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SetTenantAsync(SqlConnection connection, Guid tenantId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "EXEC sys.sp_set_session_context @key=N'tenant_id', @value=@tenantId;";
        command.Parameters.AddWithValue("@tenantId", tenantId);
        await command.ExecuteNonQueryAsync();
    }

    private static Task ClearTenantAsync(SqlConnection connection) =>
        ExecuteAsync(connection, "EXEC sys.sp_set_session_context @key=N'tenant_id', @value=NULL;");

    private static async Task<int> ScalarIntAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task<decimal> ScalarDecimalAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToDecimal(await command.ExecuteScalarAsync());
    }

    private static async Task<string> ScalarStringAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync())!;
    }

    private static async Task<Guid?> ScalarGuidAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? null : (Guid)value;
    }
}
