using Microsoft.Data.SqlClient;
using Xunit;

namespace AISEO.SqlServer.IntegrationTests;

public sealed class RowLevelSecurityTests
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
    public async Task RowLevelSecurity_FiltersReads_BlocksCrossTenantWrites_AndClearsPooledSession()
    {
        var masterConnectionString = Environment.GetEnvironmentVariable("AISEO_TEST_SQLSERVER");
        Assert.False(string.IsNullOrWhiteSpace(masterConnectionString),
            "SqlServerFact should skip this test when AISEO_TEST_SQLSERVER is not configured.");

        var databaseName = $"AISEO_Rls_{Guid.NewGuid():N}";
        var masterBuilder = new SqlConnectionStringBuilder(masterConnectionString)
        {
            InitialCatalog = "master",
            TrustServerCertificate = true,
            Encrypt = true
        };

        await using (var master = new SqlConnection(masterBuilder.ConnectionString))
        {
            await master.OpenAsync();
            await using var createDatabase = master.CreateCommand();
            createDatabase.CommandText = $"CREATE DATABASE [{databaseName}]";
            await createDatabase.ExecuteNonQueryAsync();
        }

        var testBuilder = new SqlConnectionStringBuilder(masterBuilder.ConnectionString)
        {
            InitialCatalog = databaseName,
            Pooling = true
        };
        var connectionString = testBuilder.ConnectionString;

        try
        {
            var tenantA = Guid.NewGuid();
            var tenantB = Guid.NewGuid();

            await using (var connection = new SqlConnection(connectionString))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection, """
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
                    """);

                await using (var seed = connection.CreateCommand())
                {
                    seed.CommandText = """
                        INSERT dbo.sites(id, tenant_id, name) VALUES
                            (@siteA, @tenantA, N'Site A'),
                            (@siteB, @tenantB, N'Site B');
                        INSERT dbo.licenses(id, tenant_id, license_key) VALUES
                            (@licenseA, @tenantA, N'License A'),
                            (@licenseB, @tenantB, N'License B');
                        """;
                    seed.Parameters.AddWithValue("@siteA", Guid.NewGuid());
                    seed.Parameters.AddWithValue("@siteB", Guid.NewGuid());
                    seed.Parameters.AddWithValue("@licenseA", Guid.NewGuid());
                    seed.Parameters.AddWithValue("@licenseB", Guid.NewGuid());
                    seed.Parameters.AddWithValue("@tenantA", tenantA);
                    seed.Parameters.AddWithValue("@tenantB", tenantB);
                    await seed.ExecuteNonQueryAsync();
                }

                // CREATE SCHEMA must be the only statement in its batch.
                await ExecuteAsync(connection, "CREATE SCHEMA security;");

                await ExecuteAsync(connection, """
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

                await ExecuteAsync(connection, """
                    CREATE SECURITY POLICY security.TenantIsolationPolicy
                    ADD FILTER PREDICATE security.fn_tenant_access(tenant_id) ON dbo.sites,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.sites AFTER INSERT,
                    ADD FILTER PREDICATE security.fn_tenant_access(tenant_id) ON dbo.licenses,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.licenses AFTER INSERT
                    WITH (STATE = ON);
                    """);

                await SetTenantAsync(connection, tenantA);

                Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.sites;"));
                Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.licenses;"));

                await using var crossTenantInsert = connection.CreateCommand();
                crossTenantInsert.CommandText =
                    "INSERT dbo.sites(id, tenant_id, name) VALUES (@id, @tenant, N'Forbidden')";
                crossTenantInsert.Parameters.AddWithValue("@id", Guid.NewGuid());
                crossTenantInsert.Parameters.AddWithValue("@tenant", tenantB);
                await Assert.ThrowsAsync<SqlException>(() => crossTenantInsert.ExecuteNonQueryAsync());

                await ClearTenantAsync(connection);
                Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.sites;"));
            }

            // Simulate a logical close while tenant context is still present.
            // SQL client connection reset must not leak the previous tenant to
            // the next logical borrower of a pooled connection.
            await using (var firstBorrower = new SqlConnection(connectionString))
            {
                await firstBorrower.OpenAsync();
                await SetTenantAsync(firstBorrower, tenantA);
            }

            await using (var secondBorrower = new SqlConnection(connectionString))
            {
                await secondBorrower.OpenAsync();
                var sessionTenant = await ScalarGuidAsync(
                    secondBorrower,
                    "SELECT TRY_CONVERT(uniqueidentifier, SESSION_CONTEXT(N'tenant_id'));");
                Assert.Null(sessionTenant);
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await using var master = new SqlConnection(masterBuilder.ConnectionString);
            await master.OpenAsync();
            await using var dropDatabase = master.CreateCommand();
            dropDatabase.CommandText =
                $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}];";
            await dropDatabase.ExecuteNonQueryAsync();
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
        command.CommandText =
            "EXEC sys.sp_set_session_context @key=N'tenant_id', @value=@tenantId;";
        command.Parameters.AddWithValue("@tenantId", tenantId);
        await command.ExecuteNonQueryAsync();
    }

    private static Task ClearTenantAsync(SqlConnection connection) =>
        ExecuteAsync(connection,
            "EXEC sys.sp_set_session_context @key=N'tenant_id', @value=NULL;");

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
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : (Guid)result;
    }
}
