using Microsoft.Data.SqlClient;
using Xunit;

namespace AISEO.SqlServer.IntegrationTests;

public sealed class TenantRowLevelSecurityTests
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
    public async Task PolicyFiltersAllTenantTablesAndBlocksCrossTenantInsertAndTenantReassignment()
    {
        var configured = Environment.GetEnvironmentVariable("AISEO_TEST_SQLSERVER")!;
        var databaseName = $"AISEO_RlsFull_{Guid.NewGuid():N}";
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

        var dbBuilder = new SqlConnectionStringBuilder(masterBuilder.ConnectionString)
        {
            InitialCatalog = databaseName,
            Pooling = false
        };

        try
        {
            var tenantA = Guid.NewGuid();
            var tenantB = Guid.NewGuid();
            var siteA = Guid.NewGuid();
            var siteB = Guid.NewGuid();

            await using var db = new SqlConnection(dbBuilder.ConnectionString);
            await db.OpenAsync();

            await ExecuteAsync(db, """
                CREATE TABLE dbo.sites
                (
                    id uniqueidentifier NOT NULL PRIMARY KEY,
                    tenant_id uniqueidentifier NOT NULL,
                    name nvarchar(100) NOT NULL
                );
                CREATE TABLE dbo.licenses
                (
                    id uniqueidentifier NOT NULL PRIMARY KEY,
                    tenant_id uniqueidentifier NOT NULL,
                    license_key nvarchar(100) NOT NULL
                );
                CREATE TABLE dbo.crawl_queue
                (
                    id uniqueidentifier NOT NULL PRIMARY KEY,
                    tenant_id uniqueidentifier NOT NULL,
                    url nvarchar(2048) NOT NULL
                );
                """);

            await using (var seed = db.CreateCommand())
            {
                seed.CommandText = """
                    INSERT dbo.sites(id, tenant_id, name) VALUES
                        (@siteA, @tenantA, N'Site A'),
                        (@siteB, @tenantB, N'Site B');
                    INSERT dbo.licenses(id, tenant_id, license_key) VALUES
                        (@licenseA, @tenantA, N'License A'),
                        (@licenseB, @tenantB, N'License B');
                    INSERT dbo.crawl_queue(id, tenant_id, url) VALUES
                        (@queueA, @tenantA, N'https://a.example/'),
                        (@queueB, @tenantB, N'https://b.example/');
                    """;
                seed.Parameters.AddWithValue("@siteA", siteA);
                seed.Parameters.AddWithValue("@siteB", siteB);
                seed.Parameters.AddWithValue("@licenseA", Guid.NewGuid());
                seed.Parameters.AddWithValue("@licenseB", Guid.NewGuid());
                seed.Parameters.AddWithValue("@queueA", Guid.NewGuid());
                seed.Parameters.AddWithValue("@queueB", Guid.NewGuid());
                seed.Parameters.AddWithValue("@tenantA", tenantA);
                seed.Parameters.AddWithValue("@tenantB", tenantB);
                await seed.ExecuteNonQueryAsync();
            }

            await ExecuteAsync(db, "CREATE SCHEMA security;");
            await ExecuteAsync(db, """
                EXEC(N'
                CREATE FUNCTION security.fn_tenant_access(@tenant_id uniqueidentifier)
                RETURNS TABLE WITH SCHEMABINDING
                AS
                RETURN
                (
                    SELECT 1 AS access_result
                    WHERE @tenant_id = TRY_CONVERT(uniqueidentifier, SESSION_CONTEXT(N''tenant_id''))
                )');
                """);
            await ExecuteAsync(db, """
                CREATE SECURITY POLICY security.TenantIsolationPolicy
                    ADD FILTER PREDICATE security.fn_tenant_access(tenant_id) ON dbo.sites,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.sites AFTER INSERT,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.sites AFTER UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.sites BEFORE UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.sites BEFORE DELETE,
                    ADD FILTER PREDICATE security.fn_tenant_access(tenant_id) ON dbo.licenses,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.licenses AFTER INSERT,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.licenses AFTER UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.licenses BEFORE UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.licenses BEFORE DELETE,
                    ADD FILTER PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_queue,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_queue AFTER INSERT,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_queue AFTER UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_queue BEFORE UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_queue BEFORE DELETE
                WITH (STATE = ON, SCHEMABINDING = ON);
                """);

            await SetTenantAsync(db, tenantA);

            Assert.Equal(1, await CountAsync(db, "SELECT COUNT(*) FROM dbo.sites;"));
            Assert.Equal(1, await CountAsync(db, "SELECT COUNT(*) FROM dbo.licenses;"));
            Assert.Equal(1, await CountAsync(db, "SELECT COUNT(*) FROM dbo.crawl_queue;"));

            await using (var crossTenantInsert = db.CreateCommand())
            {
                crossTenantInsert.CommandText =
                    "INSERT dbo.crawl_queue(id, tenant_id, url) VALUES (@id, @tenant, N'https://blocked.example/');";
                crossTenantInsert.Parameters.AddWithValue("@id", Guid.NewGuid());
                crossTenantInsert.Parameters.AddWithValue("@tenant", tenantB);
                await Assert.ThrowsAsync<SqlException>(() => crossTenantInsert.ExecuteNonQueryAsync());
            }

            await using (var tenantReassignment = db.CreateCommand())
            {
                tenantReassignment.CommandText =
                    "UPDATE dbo.sites SET tenant_id = @tenantB WHERE id = @siteA;";
                tenantReassignment.Parameters.AddWithValue("@tenantB", tenantB);
                tenantReassignment.Parameters.AddWithValue("@siteA", siteA);
                await Assert.ThrowsAsync<SqlException>(() => tenantReassignment.ExecuteNonQueryAsync());
            }

            Assert.Equal(0, await CountAsync(db,
                "SELECT COUNT(*) FROM dbo.crawl_queue WHERE tenant_id = @tenantB;", tenantB));

            await ClearTenantAsync(db);
            Assert.Equal(0, await CountAsync(db, "SELECT COUNT(*) FROM dbo.sites;"));
            Assert.Equal(0, await CountAsync(db, "SELECT COUNT(*) FROM dbo.licenses;"));
            Assert.Equal(0, await CountAsync(db, "SELECT COUNT(*) FROM dbo.crawl_queue;"));
        }
        finally
        {
            await using var master = new SqlConnection(masterBuilder.ConnectionString);
            await master.OpenAsync();
            await ExecuteAsync(master,
                $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}];");
        }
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
        command.CommandText = "EXEC sys.sp_set_session_context @key=N'tenant_id', @value=@tenant;";
        command.Parameters.AddWithValue("@tenant", tenantId);
        await command.ExecuteNonQueryAsync();
    }

    private static Task ClearTenantAsync(SqlConnection connection) =>
        ExecuteAsync(connection, "EXEC sys.sp_set_session_context @key=N'tenant_id', @value=NULL;");

    private static async Task<int> CountAsync(SqlConnection connection, string sql, Guid? tenantId = null)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (tenantId.HasValue)
            command.Parameters.AddWithValue("@tenantB", tenantId.Value);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }
}
