using AISEO.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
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
                await db.Database.MigrateAsync();
            }

            await using var connection = new SqlConnection(databaseConnectionString);
            await connection.OpenAsync();

            Assert.Equal(1, await ScalarIntAsync(connection, """
                SELECT COUNT(*)
                FROM sys.security_policies
                WHERE name = N'TenantIsolationPolicy' AND is_enabled = 1;
                """));

            Assert.Equal(20, await ScalarIntAsync(connection, """
                SELECT COUNT(*)
                FROM sys.security_predicates AS p
                INNER JOIN sys.security_policies AS sp
                    ON sp.object_id = p.object_id
                WHERE sp.name = N'TenantIsolationPolicy';
                """));

            Assert.Equal(4, await ScalarIntAsync(connection, """
                SELECT COUNT(DISTINCT p.target_object_id)
                FROM sys.security_predicates AS p
                INNER JOIN sys.security_policies AS sp
                    ON sp.object_id = p.object_id
                WHERE sp.name = N'TenantIsolationPolicy';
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
            await InsertPageResultAsync(connection, tenantA, siteA, queueA, "a");

            await SetTenantAsync(connection, tenantB);
            var queueB = await InsertTenantDataAsync(connection, tenantB, siteB, "b");
            await InsertPageResultAsync(connection, tenantB, siteB, queueB, "b");

            await SetTenantAsync(connection, tenantA);
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.sites;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.licenses;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_queue;"));
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_results;"));

            await SetTenantAsync(connection, tenantB);
            Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_results;"));
            await SetTenantAsync(connection, tenantA);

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
                        (id, tenant_id, site_id, url, normalized_url, depth, status, attempt_count, available_at, created_at)
                    VALUES
                        (@id, @tenantB, @siteA, N'https://blocked.example/', N'https://blocked.example/', 0, N'pending', 0, SYSUTCDATETIME(), SYSUTCDATETIME());
                    """;
                crossTenantInsert.Parameters.AddWithValue("@id", Guid.NewGuid());
                crossTenantInsert.Parameters.AddWithValue("@tenantB", tenantB);
                crossTenantInsert.Parameters.AddWithValue("@siteA", siteB);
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

            await ClearTenantAsync(connection);
            Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.sites;"));
            Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.licenses;"));
            Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_queue;"));
            Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.crawl_page_results;"));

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

            // Exercise the real Down migration and ensure only the page-result
            // table's five predicates are removed, leaving the original policy intact.
            await using (var rollbackDb = new AppDbContext(options, new TenantContext()))
            {
                await rollbackDb.Database.MigrateAsync(
                    "20261124140000_ApplyTenantRowLevelSecurity");
            }

            Assert.Equal(0, await ScalarIntAsync(connection, """
                SELECT COUNT(*) FROM sys.tables
                WHERE name = N'crawl_page_results' AND schema_id = SCHEMA_ID(N'dbo');
                """));
            Assert.Equal(15, await ScalarIntAsync(connection, """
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

    private static async Task InsertPageResultAsync(
        SqlConnection connection,
        Guid tenantId,
        Guid siteId,
        Guid queueId,
        string suffix)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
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
                @id, @tenantId, @siteId, @queueId, @url, @url,
                200, N'text/html', @title, N'', @url,
                N'', N'en', 10, 1, 2, 3, 1, 0,
                N'{}', SYSUTCDATETIME()
            );
            """;
        command.Parameters.AddWithValue("@id", Guid.NewGuid());
        command.Parameters.AddWithValue("@tenantId", tenantId);
        command.Parameters.AddWithValue("@siteId", siteId);
        command.Parameters.AddWithValue("@queueId", queueId);
        command.Parameters.AddWithValue("@url", $"https://{suffix}.example/");
        command.Parameters.AddWithValue("@title", $"Page {suffix}");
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

    private static async Task<Guid?> ScalarGuidAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? null : (Guid)value;
    }
}
