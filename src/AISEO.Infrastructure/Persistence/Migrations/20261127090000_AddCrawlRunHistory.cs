using AISEO.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AISEO.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261127090000_AddCrawlRunHistory")]
public sealed class AddCrawlRunHistory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE dbo.crawl_runs
            (
                id uniqueidentifier NOT NULL CONSTRAINT PK_crawl_runs PRIMARY KEY,
                tenant_id uniqueidentifier NOT NULL,
                site_id uniqueidentifier NOT NULL,
                status nvarchar(24) NOT NULL,
                created_at datetimeoffset NOT NULL,
                started_at datetimeoffset NULL,
                completed_at datetimeoffset NULL,
                CONSTRAINT AK_crawl_runs_tenant_site_id UNIQUE (tenant_id, site_id, id),
                CONSTRAINT FK_crawl_runs_sites
                    FOREIGN KEY (tenant_id, site_id)
                    REFERENCES dbo.sites (tenant_id, id),
                CONSTRAINT CK_crawl_runs_status
                    CHECK (status IN
                        (N'queued', N'running', N'completed', N'completed_with_errors', N'failed'))
            );

            CREATE UNIQUE INDEX UX_crawl_runs_one_active_per_site
                ON dbo.crawl_runs (tenant_id, site_id)
                WHERE status IN (N'queued', N'running');

            CREATE INDEX IX_crawl_runs_tenant_site_created_at
                ON dbo.crawl_runs (tenant_id, site_id, created_at);

            CREATE INDEX IX_crawl_runs_tenant_status_created_at
                ON dbo.crawl_runs (tenant_id, status, created_at);

            ALTER TABLE dbo.crawl_queue
                ADD crawl_run_id uniqueidentifier NULL;
            """);

        // Run the backfill in a separate SQL batch. SQL Server compiles a batch
        // before executing its ALTER TABLE statement, so referencing crawl_run_id
        // later in the same batch can fail with "Invalid column name".
        migrationBuilder.Sql("""
            -- RLS filters crawl_queue by SESSION_CONTEXT('tenant_id'). A migration
            -- connection has no request tenant, so backfill one tenant at a time
            -- instead of disabling the security policy or reading across tenants.
            DECLARE @tenantId uniqueidentifier;
            DECLARE @legacyRuns TABLE
            (
                tenant_id uniqueidentifier NOT NULL,
                site_id uniqueidentifier NOT NULL,
                id uniqueidentifier NOT NULL
            );

            DECLARE tenant_cursor CURSOR LOCAL FAST_FORWARD FOR
                SELECT id
                FROM dbo.tenants
                ORDER BY id;

            BEGIN TRY
                OPEN tenant_cursor;
                FETCH NEXT FROM tenant_cursor INTO @tenantId;

                WHILE @@FETCH_STATUS = 0
                BEGIN
                    EXEC sys.sp_set_session_context
                        @key = N'tenant_id',
                        @value = @tenantId;

                    DELETE FROM @legacyRuns;

                    INSERT @legacyRuns (tenant_id, site_id, id)
                    SELECT legacy.tenant_id, legacy.site_id, NEWID()
                    FROM
                    (
                        SELECT DISTINCT tenant_id, site_id
                        FROM dbo.crawl_queue
                        WHERE tenant_id = @tenantId
                    ) AS legacy;

                    INSERT dbo.crawl_runs
                        (id, tenant_id, site_id, status, created_at, started_at, completed_at)
                    SELECT
                        legacy.id,
                        queue.tenant_id,
                        queue.site_id,
                        CASE
                            WHEN SUM(CASE
                                WHEN queue.status = N'leased'
                                  OR (queue.status = N'pending' AND queue.started_at IS NOT NULL)
                                THEN 1 ELSE 0 END) > 0
                                THEN N'running'
                            WHEN SUM(CASE WHEN queue.status = N'pending' THEN 1 ELSE 0 END) > 0
                                THEN N'queued'
                            WHEN SUM(CASE WHEN queue.status = N'failed' THEN 1 ELSE 0 END) > 0
                                THEN CASE
                                    WHEN SUM(CASE WHEN queue.status = N'completed' THEN 1 ELSE 0 END) > 0
                                        THEN N'completed_with_errors'
                                    ELSE N'failed'
                                END
                            ELSE N'completed'
                        END,
                        MIN(queue.created_at),
                        MIN(queue.started_at),
                        CASE
                            WHEN SUM(CASE WHEN queue.status IN (N'pending', N'leased') THEN 1 ELSE 0 END) > 0
                                THEN NULL
                            ELSE MAX(queue.completed_at)
                        END
                    FROM dbo.crawl_queue AS queue
                    INNER JOIN @legacyRuns AS legacy
                        ON legacy.tenant_id = queue.tenant_id
                       AND legacy.site_id = queue.site_id
                    WHERE queue.tenant_id = @tenantId
                    GROUP BY legacy.id, queue.tenant_id, queue.site_id;

                    UPDATE queue
                    SET crawl_run_id = legacy.id
                    FROM dbo.crawl_queue AS queue
                    INNER JOIN @legacyRuns AS legacy
                        ON legacy.tenant_id = queue.tenant_id
                       AND legacy.site_id = queue.site_id
                    WHERE queue.tenant_id = @tenantId;

                    FETCH NEXT FROM tenant_cursor INTO @tenantId;
                END;

                CLOSE tenant_cursor;
                DEALLOCATE tenant_cursor;

                -- Do not leak a migration tenant into the connection pool.
                EXEC sys.sp_set_session_context
                    @key = N'tenant_id',
                    @value = NULL;
            END TRY
            BEGIN CATCH
                IF CURSOR_STATUS('local', 'tenant_cursor') >= 0
                    CLOSE tenant_cursor;

                IF CURSOR_STATUS('local', 'tenant_cursor') > -3
                    DEALLOCATE tenant_cursor;

                EXEC sys.sp_set_session_context
                    @key = N'tenant_id',
                    @value = NULL;

                THROW;
            END CATCH;

            ALTER TABLE dbo.crawl_queue
                ALTER COLUMN crawl_run_id uniqueidentifier NOT NULL;

            DROP INDEX UX_crawl_queue_site_url ON dbo.crawl_queue;

            CREATE UNIQUE INDEX UX_crawl_queue_site_run_url
                ON dbo.crawl_queue (site_id, crawl_run_id, normalized_url);

            CREATE INDEX IX_crawl_queue_tenant_site_crawl_run
                ON dbo.crawl_queue (tenant_id, site_id, crawl_run_id);

            CREATE INDEX IX_crawl_queue_tenant_run_status
                ON dbo.crawl_queue (tenant_id, crawl_run_id, status);

            ALTER TABLE dbo.crawl_queue
                ADD CONSTRAINT FK_crawl_queue_crawl_runs
                    FOREIGN KEY (tenant_id, site_id, crawl_run_id)
                    REFERENCES dbo.crawl_runs (tenant_id, site_id, id);

            EXEC(N'
                ALTER SECURITY POLICY security.TenantIsolationPolicy
                    ADD FILTER PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_runs,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_runs AFTER INSERT,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_runs AFTER UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_runs BEFORE UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_runs BEFORE DELETE;
            ');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- Do not silently discard history. RLS hides queue rows when the
            -- migration connection has no tenant context, so inspect each tenant
            -- under its own SESSION_CONTEXT rather than relying on an ambient one.
            DECLARE @tenantId uniqueidentifier;
            DECLARE @hasRepeatedUrls bit = 0;
            DECLARE tenant_cursor CURSOR LOCAL FAST_FORWARD FOR
                SELECT id
                FROM dbo.tenants
                ORDER BY id;

            BEGIN TRY
                OPEN tenant_cursor;
                FETCH NEXT FROM tenant_cursor INTO @tenantId;

                WHILE @@FETCH_STATUS = 0 AND @hasRepeatedUrls = 0
                BEGIN
                    EXEC sys.sp_set_session_context
                        @key = N'tenant_id',
                        @value = @tenantId;

                    IF EXISTS
                    (
                        SELECT 1
                        FROM dbo.crawl_queue
                        GROUP BY site_id, normalized_url
                        HAVING COUNT_BIG(*) > 1
                    )
                        SET @hasRepeatedUrls = 1;

                    FETCH NEXT FROM tenant_cursor INTO @tenantId;
                END;

                CLOSE tenant_cursor;
                DEALLOCATE tenant_cursor;

                EXEC sys.sp_set_session_context
                    @key = N'tenant_id',
                    @value = NULL;

                IF @hasRepeatedUrls = 1
                BEGIN
                    ;THROW 51000, 'Cannot downgrade crawl history while repeated crawl-run queue rows exist.', 1;
                END;
            END TRY
            BEGIN CATCH
                IF CURSOR_STATUS('local', 'tenant_cursor') >= 0
                    CLOSE tenant_cursor;

                IF CURSOR_STATUS('local', 'tenant_cursor') > -3
                    DEALLOCATE tenant_cursor;

                EXEC sys.sp_set_session_context
                    @key = N'tenant_id',
                    @value = NULL;

                THROW;
            END CATCH;

            EXEC(N'
                ALTER SECURITY POLICY security.TenantIsolationPolicy
                    DROP FILTER PREDICATE ON dbo.crawl_runs,
                    DROP BLOCK PREDICATE ON dbo.crawl_runs AFTER INSERT,
                    DROP BLOCK PREDICATE ON dbo.crawl_runs AFTER UPDATE,
                    DROP BLOCK PREDICATE ON dbo.crawl_runs BEFORE UPDATE,
                    DROP BLOCK PREDICATE ON dbo.crawl_runs BEFORE DELETE;
            ');

            ALTER TABLE dbo.crawl_queue
                DROP CONSTRAINT FK_crawl_queue_crawl_runs;

            DROP INDEX UX_crawl_runs_one_active_per_site ON dbo.crawl_runs;
            DROP INDEX IX_crawl_queue_tenant_run_status ON dbo.crawl_queue;
            DROP INDEX IX_crawl_queue_tenant_site_crawl_run ON dbo.crawl_queue;
            DROP INDEX UX_crawl_queue_site_run_url ON dbo.crawl_queue;

            CREATE UNIQUE INDEX UX_crawl_queue_site_url
                ON dbo.crawl_queue (site_id, normalized_url);

            ALTER TABLE dbo.crawl_queue DROP COLUMN crawl_run_id;
            DROP TABLE dbo.crawl_runs;
            """);
    }
}
