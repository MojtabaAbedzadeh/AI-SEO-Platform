using System.Collections.Concurrent;
using System.Net;
using System.Text;
using AISEO.Application.SeoScoring.Services;
using AISEO.Crawler.Http;
using AISEO.Crawler.Parsing;
using AISEO.Crawler.Robots;
using AISEO.Crawler.Security;
using AISEO.Crawler.Sitemaps;
using AISEO.Infrastructure.Persistence;
using AISEO.Worker;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AISEO.SqlServer.IntegrationTests;

public sealed class CrawlWorkerRobotsIntegrationTests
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
    public async Task WorkerSkipsRobotsDisallowedSeedWithoutFetchingIt()
    {
        var result = await RunWorkerAsync(
            "/private",
            "User-agent: *\nDisallow: /private\n",
            "<html><body><h1>Must not be fetched</h1></body></html>");

        Assert.Equal("skipped", result.QueueStatus);
        Assert.Equal("ROBOTS_DISALLOWED", result.LastErrorCode);
        Assert.Equal(0, result.PageResultCount);
        Assert.DoesNotContain("/private", result.RequestedPaths);
    }

    [SqlServerFact]
    public async Task WorkerDoesNotEnqueueOutgoingLinksFromPageLevelNofollow()
    {
        var result = await RunWorkerAsync(
            "/page",
            "User-agent: *\n",
            """
            <html>
              <head><title>Page with nofollow</title><meta name="robots" content="nofollow"></head>
              <body><h1>Page</h1><a href="/child">Child page</a></body>
            </html>
            """);

        Assert.Equal("completed", result.QueueStatus);
        Assert.Null(result.LastErrorCode);
        Assert.Equal(1, result.PageResultCount);
        Assert.Equal(1, result.QueueCount);
        Assert.True(result.IsNoFollow);
        Assert.Equal("seed", result.DiscoverySource);
        Assert.DoesNotContain("/child", result.RequestedPaths);
    }

    private static async Task<WorkerRunResult> RunWorkerAsync(
        string seedPath,
        string robotsContent,
        string pageHtml)
    {
        var configured = Environment.GetEnvironmentVariable("AISEO_TEST_SQLSERVER")!;
        var databaseName = $"AISEO_CrawlPolicy_{Guid.NewGuid():N}";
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
            Pooling = false
        };
        var databaseConnectionString = databaseBuilder.ConnectionString;
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(databaseConnectionString)
            .Options;

        try
        {
            await using (var migrationDb = new AppDbContext(dbOptions, new TenantContext()))
                await migrationDb.Database.MigrateAsync();

            var tenantId = Guid.NewGuid();
            var siteId = Guid.NewGuid();
            var crawlRunId = Guid.NewGuid();
            var queueId = Guid.NewGuid();
            var host = $"crawl-{tenantId:N}.example";
            var seedUrl = $"https://{host}{seedPath}";

            await using (var seedConnection = new SqlConnection(databaseConnectionString))
            {
                await seedConnection.OpenAsync();
                await ExecuteAsync(seedConnection, """
                    INSERT dbo.tenants
                        (id, parent_tenant_id, tenant_type, name, slug, status, locale, timezone, settings, created_at)
                    VALUES
                        (@tenantId, NULL, N'customer', N'Crawl Policy Test', @slug, N'active',
                         N'en-US', N'UTC', N'{}', SYSUTCDATETIME());
                    """,
                    ("@tenantId", tenantId),
                    ("@slug", $"crawl-policy-{tenantId:N}"));

                await SetTenantAsync(seedConnection, tenantId);
                await ExecuteAsync(seedConnection, """
                    INSERT dbo.sites
                        (id, tenant_id, name, canonical_url, normalized_domain, cms_type, status, settings, created_at)
                    VALUES
                        (@siteId, @tenantId, N'Crawl Policy Test Site', @canonicalUrl, @domain,
                         N'unknown', N'active', N'{}', SYSUTCDATETIME());

                    INSERT dbo.crawl_runs
                        (id, tenant_id, site_id, status, created_at)
                    VALUES
                        (@crawlRunId, @tenantId, @siteId, N'queued', SYSUTCDATETIME());

                    INSERT dbo.crawl_queue
                        (id, tenant_id, site_id, crawl_run_id, url, normalized_url, depth,
                         status, attempt_count, available_at, created_at)
                    VALUES
                        (@queueId, @tenantId, @siteId, @crawlRunId, @url, @url, 0,
                         N'pending', 0, SYSUTCDATETIME(), SYSUTCDATETIME());
                    """,
                    ("@siteId", siteId),
                    ("@tenantId", tenantId),
                    ("@canonicalUrl", $"https://{host}/"),
                    ("@domain", host),
                    ("@crawlRunId", crawlRunId),
                    ("@queueId", queueId),
                    ("@url", seedUrl));
                await ClearTenantAsync(seedConnection);
            }

            var handlerFactory = new RecordingHandlerFactory(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.Equals("/robots.txt", StringComparison.OrdinalIgnoreCase))
                    return TextResponse(robotsContent, "text/plain");

                if (path is "/sitemap.xml" or "/sitemap_index.xml")
                    return new HttpResponseMessage(HttpStatusCode.NotFound);

                if (path.Equals(seedPath, StringComparison.OrdinalIgnoreCase))
                    return TextResponse(pageHtml, "text/html");

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var httpClient = new SafeCrawlerHttpClient(
                new CrawlTargetValidator(new FakeDnsResolver(IPAddress.Parse("93.184.216.34"))),
                handlerFactory,
                new CrawlerFetchOptions { UserAgent = "AISEO-Crawler" });

            var services = new ServiceCollection();
            services.AddScoped<TenantContext>();
            services.AddScoped(sp => new AppDbContext(dbOptions, sp.GetRequiredService<TenantContext>()));
            await using var provider = services.BuildServiceProvider();

            var workerOptions = new CrawlWorkerOptions
            {
                PollIntervalSeconds = 1,
                LeaseDurationSeconds = 30,
                MaxAttempts = 1,
                MaxDepth = 2,
                MaxPagesPerSite = 10,
                UserAgent = "AISEO-Crawler"
            };

            using var worker = new DurableCrawlWorker(
                provider.GetRequiredService<IServiceScopeFactory>(),
                httpClient,
                new HtmlPageParser(),
                new RobotsTxtService(httpClient, new RobotsTxtParser()),
                new SitemapDiscoveryService(httpClient, new SitemapXmlParser()),
                SeoScoringService.CreateDefault(),
                Options.Create(workerOptions),
                NullLogger<DurableCrawlWorker>.Instance);

            await worker.StartAsync(CancellationToken.None);

            string queueStatus;
            string? lastErrorCode;
            int pageResultCount;
            int queueCount;
            bool isNoFollow;
            string? discoverySource;

            try
            {
                await using var verification = new SqlConnection(databaseConnectionString);
                await verification.OpenAsync();
                await SetTenantAsync(verification, tenantId);

                var deadline = DateTimeOffset.UtcNow.AddSeconds(25);
                queueStatus = "pending";
                while (DateTimeOffset.UtcNow < deadline)
                {
                    queueStatus = await ScalarStringAsync(
                        verification,
                        "SELECT status FROM dbo.crawl_queue WHERE id = @queueId;",
                        ("@queueId", queueId));

                    if (queueStatus is "completed" or "skipped" or "failed")
                        break;

                    await Task.Delay(100);
                }

                Assert.Contains(queueStatus, new[] { "completed", "skipped" });

                lastErrorCode = await ScalarNullableStringAsync(
                    verification,
                    "SELECT last_error_code FROM dbo.crawl_queue WHERE id = @queueId;",
                    ("@queueId", queueId));
                pageResultCount = await ScalarIntAsync(
                    verification,
                    "SELECT COUNT(*) FROM dbo.crawl_page_results WHERE crawl_queue_id = @queueId;",
                    ("@queueId", queueId));
                queueCount = await ScalarIntAsync(
                    verification,
                    "SELECT COUNT(*) FROM dbo.crawl_queue WHERE crawl_run_id = @crawlRunId;",
                    ("@crawlRunId", crawlRunId));
                isNoFollow = pageResultCount > 0 && await ScalarIntAsync(
                    verification,
                    "SELECT CONVERT(int, is_nofollow) FROM dbo.crawl_page_results WHERE crawl_queue_id = @queueId;",
                    ("@queueId", queueId)) == 1;
                discoverySource = pageResultCount > 0
                    ? await ScalarStringAsync(
                        verification,
                        "SELECT discovery_source FROM dbo.crawl_page_results WHERE crawl_queue_id = @queueId;",
                        ("@queueId", queueId))
                    : null;

                await ClearTenantAsync(verification);
            }
            finally
            {
                await worker.StopAsync(CancellationToken.None);
            }

            return new WorkerRunResult(
                queueStatus,
                lastErrorCode,
                pageResultCount,
                queueCount,
                isNoFollow,
                discoverySource,
                handlerFactory.RequestedPaths.ToArray());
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

    private static HttpResponseMessage TextResponse(string content, string mediaType) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(content, Encoding.UTF8, mediaType)
        };

    private static async Task ExecuteAsync(
        SqlConnection connection,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SetTenantAsync(SqlConnection connection, Guid tenantId) =>
        await ExecuteAsync(connection,
            "EXEC sys.sp_set_session_context @key=N'tenant_id', @value=@tenantId;",
            ("@tenantId", tenantId));

    private static Task ClearTenantAsync(SqlConnection connection) =>
        ExecuteAsync(connection, "EXEC sys.sp_set_session_context @key=N'tenant_id', @value=NULL;");

    private static async Task<string> ScalarStringAsync(
        SqlConnection connection,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return Convert.ToString(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string?> ScalarNullableStringAsync(
        SqlConnection connection,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        var scalarValue = await command.ExecuteScalarAsync();
        return scalarValue is null or DBNull ? null : Convert.ToString(scalarValue);
    }

    private static async Task<int> ScalarIntAsync(
        SqlConnection connection,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private sealed record WorkerRunResult(
        string QueueStatus,
        string? LastErrorCode,
        int PageResultCount,
        int QueueCount,
        bool IsNoFollow,
        string? DiscoverySource,
        string[] RequestedPaths);

    private sealed class FakeDnsResolver(IPAddress address) : IDnsResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) =>
            Task.FromResult(new[] { address });
    }

    private sealed class RecordingHandlerFactory(
        Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : IPinnedHttpMessageHandlerFactory
    {
        public ConcurrentQueue<string> RequestedPaths { get; } = new();

        public HttpMessageHandler Create(Uri target, IReadOnlyList<IPAddress> validatedAddresses) =>
            new StubHandler(request =>
            {
                RequestedPaths.Enqueue(request.RequestUri!.AbsolutePath);
                return responseFactory(request);
            });
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
