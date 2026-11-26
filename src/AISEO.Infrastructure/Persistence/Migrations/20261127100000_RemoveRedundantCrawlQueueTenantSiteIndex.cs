using AISEO.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AISEO.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261127100000_RemoveRedundantCrawlQueueTenantSiteIndex")]
public sealed class RemoveRedundantCrawlQueueTenantSiteIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- The newer (tenant_id, site_id, crawl_run_id) index covers
            -- the tenant/site prefix, so the legacy two-column index is redundant.
            DROP INDEX IX_crawl_queue_tenant_id_site_id ON dbo.crawl_queue;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE INDEX IX_crawl_queue_tenant_id_site_id
                ON dbo.crawl_queue (tenant_id, site_id);
            """);
    }
}
