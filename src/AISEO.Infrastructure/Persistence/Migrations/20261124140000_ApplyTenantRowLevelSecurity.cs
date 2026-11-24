using AISEO.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AISEO.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261124140000_ApplyTenantRowLevelSecurity")]
public sealed class ApplyTenantRowLevelSecurity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Keep schema creation, function creation and policy creation in separate
        // SQL batches. SQL Server compiles a batch before executing it; a static
        // reference to security.* in the same batch can fail before CREATE SCHEMA runs.
        migrationBuilder.Sql("""
            IF OBJECT_ID(N'security.TenantIsolationPolicy', N'SP') IS NOT NULL
                THROW 51000, 'TenantIsolationPolicy already exists. Review the existing policy before applying this migration.', 1;

            IF OBJECT_ID(N'security.fn_tenant_access', N'IF') IS NOT NULL
                THROW 51001, 'security.fn_tenant_access already exists. Review the existing function before applying this migration.', 1;

            IF SCHEMA_ID(N'security') IS NULL
                EXEC(N'CREATE SCHEMA [security] AUTHORIZATION [dbo]');
            """);

        migrationBuilder.Sql("""
            EXEC(N'
                CREATE FUNCTION security.fn_tenant_access(@tenant_id uniqueidentifier)
                RETURNS TABLE WITH SCHEMABINDING
                AS
                RETURN
                (
                    SELECT 1 AS access_result
                    WHERE @tenant_id =
                        TRY_CONVERT(uniqueidentifier, SESSION_CONTEXT(N''tenant_id''))
                )');
            """);

        migrationBuilder.Sql("""
            EXEC(N'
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
                WITH (STATE = ON);
            ');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF OBJECT_ID(N'security.TenantIsolationPolicy', N'SP') IS NOT NULL
                DROP SECURITY POLICY security.TenantIsolationPolicy;
            """);

        migrationBuilder.Sql("""
            IF OBJECT_ID(N'security.fn_tenant_access', N'IF') IS NOT NULL
                DROP FUNCTION security.fn_tenant_access;
            """);

        migrationBuilder.Sql("""
            IF SCHEMA_ID(N'security') IS NOT NULL
               AND NOT EXISTS
               (
                   SELECT 1
                   FROM sys.objects
                   WHERE schema_id = SCHEMA_ID(N'security')
               )
                EXEC(N'DROP SCHEMA [security]');
            """);
    }
}
