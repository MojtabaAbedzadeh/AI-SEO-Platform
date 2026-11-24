using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using AISEO.Infrastructure.Persistence;

namespace AISEO.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261124150000_AddCrawlPageResults")]
public sealed class AddCrawlPageResults : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE dbo.crawl_page_results
            (
                id uniqueidentifier NOT NULL CONSTRAINT PK_crawl_page_results PRIMARY KEY,
                tenant_id uniqueidentifier NOT NULL,
                site_id uniqueidentifier NOT NULL,
                crawl_queue_id uniqueidentifier NOT NULL,
                requested_url nvarchar(2048) NOT NULL,
                final_url nvarchar(2048) NOT NULL,
                http_status int NULL,
                content_type nvarchar(128) NULL,
                title nvarchar(max) NOT NULL,
                meta_description nvarchar(max) NOT NULL,
                canonical_url nvarchar(2048) NOT NULL,
                robots nvarchar(500) NOT NULL,
                language nvarchar(32) NOT NULL,
                word_count int NOT NULL,
                h1_count int NOT NULL,
                h2_count int NOT NULL,
                internal_link_count int NOT NULL,
                external_link_count int NOT NULL,
                images_missing_alt_count int NOT NULL,
                analysis_json nvarchar(max) NOT NULL,
                crawled_at datetimeoffset NOT NULL,
                CONSTRAINT FK_crawl_page_results_sites
                    FOREIGN KEY (tenant_id, site_id)
                    REFERENCES dbo.sites (tenant_id, id),
                CONSTRAINT FK_crawl_page_results_queue
                    FOREIGN KEY (crawl_queue_id)
                    REFERENCES dbo.crawl_queue (id),
                CONSTRAINT UX_crawl_page_results_queue UNIQUE (crawl_queue_id),
                CONSTRAINT CK_crawl_page_results_analysis_json
                    CHECK (ISJSON(analysis_json) = 1)
            );

            CREATE INDEX IX_crawl_page_results_tenant_site_crawled
                ON dbo.crawl_page_results (tenant_id, site_id, crawled_at DESC);
            """);

        migrationBuilder.Sql("""
            EXEC(N'
                ALTER SECURITY POLICY security.TenantIsolationPolicy
                    ADD FILTER PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_results,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_results AFTER INSERT,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_results AFTER UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_results BEFORE UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_results BEFORE DELETE
                WITH (STATE = ON);
            ');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER SECURITY POLICY security.TenantIsolationPolicy
                DROP FILTER PREDICATE ON dbo.crawl_page_results,
                DROP BLOCK PREDICATE ON dbo.crawl_page_results AFTER INSERT,
                DROP BLOCK PREDICATE ON dbo.crawl_page_results AFTER UPDATE,
                DROP BLOCK PREDICATE ON dbo.crawl_page_results BEFORE UPDATE,
                DROP BLOCK PREDICATE ON dbo.crawl_page_results BEFORE DELETE;
            """);

        migrationBuilder.Sql("DROP TABLE dbo.crawl_page_results;");
    }
}
