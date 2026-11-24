using AISEO.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AISEO.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261124160000_NormalizeCrawlPageData")]
public sealed class NormalizeCrawlPageData : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE dbo.crawl_page_results
                ADD CONSTRAINT UQ_crawl_page_results_tenant_id_id
                UNIQUE (tenant_id, id);

            CREATE TABLE dbo.crawl_page_headings
            (
                id uniqueidentifier NOT NULL CONSTRAINT PK_crawl_page_headings PRIMARY KEY,
                tenant_id uniqueidentifier NOT NULL,
                page_result_id uniqueidentifier NOT NULL,
                position int NOT NULL,
                level nvarchar(2) NOT NULL,
                heading_text nvarchar(max) NOT NULL,
                CONSTRAINT FK_crawl_page_headings_page_result
                    FOREIGN KEY (tenant_id, page_result_id)
                    REFERENCES dbo.crawl_page_results (tenant_id, id) ON DELETE CASCADE
            );

            CREATE TABLE dbo.crawl_page_links
            (
                id uniqueidentifier NOT NULL CONSTRAINT PK_crawl_page_links PRIMARY KEY,
                tenant_id uniqueidentifier NOT NULL,
                page_result_id uniqueidentifier NOT NULL,
                position int NOT NULL,
                url nvarchar(2048) NOT NULL,
                anchor_text nvarchar(max) NOT NULL,
                rel nvarchar(500) NOT NULL,
                is_internal bit NOT NULL,
                is_nofollow bit NOT NULL,
                CONSTRAINT FK_crawl_page_links_page_result
                    FOREIGN KEY (tenant_id, page_result_id)
                    REFERENCES dbo.crawl_page_results (tenant_id, id) ON DELETE CASCADE
            );

            CREATE TABLE dbo.crawl_page_images
            (
                id uniqueidentifier NOT NULL CONSTRAINT PK_crawl_page_images PRIMARY KEY,
                tenant_id uniqueidentifier NOT NULL,
                page_result_id uniqueidentifier NOT NULL,
                position int NOT NULL,
                url nvarchar(2048) NOT NULL,
                alt_text nvarchar(max) NOT NULL,
                has_alt_attribute bit NOT NULL,
                CONSTRAINT FK_crawl_page_images_page_result
                    FOREIGN KEY (tenant_id, page_result_id)
                    REFERENCES dbo.crawl_page_results (tenant_id, id) ON DELETE CASCADE
            );

            CREATE TABLE dbo.crawl_page_alternate_languages
            (
                id uniqueidentifier NOT NULL CONSTRAINT PK_crawl_page_alternate_languages PRIMARY KEY,
                tenant_id uniqueidentifier NOT NULL,
                page_result_id uniqueidentifier NOT NULL,
                position int NOT NULL,
                language nvarchar(32) NOT NULL,
                url nvarchar(2048) NOT NULL,
                CONSTRAINT FK_crawl_page_alternate_languages_page_result
                    FOREIGN KEY (tenant_id, page_result_id)
                    REFERENCES dbo.crawl_page_results (tenant_id, id) ON DELETE CASCADE
            );

            CREATE TABLE dbo.crawl_page_structured_data
            (
                id uniqueidentifier NOT NULL CONSTRAINT PK_crawl_page_structured_data PRIMARY KEY,
                tenant_id uniqueidentifier NOT NULL,
                page_result_id uniqueidentifier NOT NULL,
                position int NOT NULL,
                json_ld nvarchar(max) NOT NULL,
                types_json nvarchar(max) NOT NULL,
                CONSTRAINT FK_crawl_page_structured_data_page_result
                    FOREIGN KEY (tenant_id, page_result_id)
                    REFERENCES dbo.crawl_page_results (tenant_id, id) ON DELETE CASCADE,
                CONSTRAINT CK_crawl_page_structured_data_json
                    CHECK (ISJSON(json_ld) = 1 AND ISJSON(types_json) = 1)
            );

            CREATE INDEX IX_crawl_page_headings_result
                ON dbo.crawl_page_headings (tenant_id, page_result_id, position);
            CREATE INDEX IX_crawl_page_links_result
                ON dbo.crawl_page_links (tenant_id, page_result_id, position);
            CREATE INDEX IX_crawl_page_links_url
                ON dbo.crawl_page_links (tenant_id, url);
            CREATE INDEX IX_crawl_page_images_result
                ON dbo.crawl_page_images (tenant_id, page_result_id, position);
            CREATE INDEX IX_crawl_page_alternate_languages_result
                ON dbo.crawl_page_alternate_languages (tenant_id, page_result_id, position);
            CREATE INDEX IX_crawl_page_structured_data_result
                ON dbo.crawl_page_structured_data (tenant_id, page_result_id, position);
            """);

        migrationBuilder.Sql("""
            EXEC(N'
                ALTER SECURITY POLICY security.TenantIsolationPolicy
                    ADD FILTER PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_headings,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_headings AFTER INSERT,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_headings AFTER UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_headings BEFORE UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_headings BEFORE DELETE,

                    ADD FILTER PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_links,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_links AFTER INSERT,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_links AFTER UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_links BEFORE UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_links BEFORE DELETE,

                    ADD FILTER PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_images,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_images AFTER INSERT,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_images AFTER UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_images BEFORE UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_images BEFORE DELETE,

                    ADD FILTER PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_alternate_languages,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_alternate_languages AFTER INSERT,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_alternate_languages AFTER UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_alternate_languages BEFORE UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_alternate_languages BEFORE DELETE,

                    ADD FILTER PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_structured_data,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_structured_data AFTER INSERT,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_structured_data AFTER UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_structured_data BEFORE UPDATE,
                    ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.crawl_page_structured_data BEFORE DELETE;
            ');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            EXEC(N'
                ALTER SECURITY POLICY security.TenantIsolationPolicy
                    DROP FILTER PREDICATE ON dbo.crawl_page_headings,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_headings AFTER INSERT,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_headings AFTER UPDATE,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_headings BEFORE UPDATE,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_headings BEFORE DELETE,

                    DROP FILTER PREDICATE ON dbo.crawl_page_links,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_links AFTER INSERT,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_links AFTER UPDATE,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_links BEFORE UPDATE,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_links BEFORE DELETE,

                    DROP FILTER PREDICATE ON dbo.crawl_page_images,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_images AFTER INSERT,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_images AFTER UPDATE,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_images BEFORE UPDATE,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_images BEFORE DELETE,

                    DROP FILTER PREDICATE ON dbo.crawl_page_alternate_languages,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_alternate_languages AFTER INSERT,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_alternate_languages AFTER UPDATE,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_alternate_languages BEFORE UPDATE,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_alternate_languages BEFORE DELETE,

                    DROP FILTER PREDICATE ON dbo.crawl_page_structured_data,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_structured_data AFTER INSERT,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_structured_data AFTER UPDATE,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_structured_data BEFORE UPDATE,
                    DROP BLOCK PREDICATE ON dbo.crawl_page_structured_data BEFORE DELETE;
            ');

            DROP TABLE dbo.crawl_page_structured_data;
            DROP TABLE dbo.crawl_page_alternate_languages;
            DROP TABLE dbo.crawl_page_images;
            DROP TABLE dbo.crawl_page_links;
            DROP TABLE dbo.crawl_page_headings;

            ALTER TABLE dbo.crawl_page_results
                DROP CONSTRAINT UQ_crawl_page_results_tenant_id_id;
            """);
    }
}
