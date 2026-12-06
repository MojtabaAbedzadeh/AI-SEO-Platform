using AISEO.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AISEO.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261206194500_AddRobotsSitemapMetadata")]
public sealed class AddRobotsSitemapMetadata : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE dbo.crawl_queue
                ADD discovery_source nvarchar(32) NOT NULL
                    CONSTRAINT DF_crawl_queue_discovery_source DEFAULT N'seed';

            ALTER TABLE dbo.crawl_page_results
                ADD x_robots_tag nvarchar(1000) NOT NULL
                    CONSTRAINT DF_crawl_page_results_x_robots_tag DEFAULT N'',
                    effective_robots nvarchar(500) NOT NULL
                    CONSTRAINT DF_crawl_page_results_effective_robots DEFAULT N'',
                    is_noindex bit NOT NULL
                    CONSTRAINT DF_crawl_page_results_is_noindex DEFAULT 0,
                    is_nofollow bit NOT NULL
                    CONSTRAINT DF_crawl_page_results_is_nofollow DEFAULT 0,
                    robots_allowed bit NOT NULL
                    CONSTRAINT DF_crawl_page_results_robots_allowed DEFAULT 1,
                    robots_policy_status nvarchar(24) NOT NULL
                    CONSTRAINT DF_crawl_page_results_robots_policy_status DEFAULT N'unknown',
                    robots_decision nvarchar(1000) NOT NULL
                    CONSTRAINT DF_crawl_page_results_robots_decision DEFAULT N'not_evaluated',
                    discovery_source nvarchar(32) NOT NULL
                    CONSTRAINT DF_crawl_page_results_discovery_source DEFAULT N'seed';
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE dbo.crawl_page_results DROP CONSTRAINT DF_crawl_page_results_x_robots_tag;
            ALTER TABLE dbo.crawl_page_results DROP CONSTRAINT DF_crawl_page_results_effective_robots;
            ALTER TABLE dbo.crawl_page_results DROP CONSTRAINT DF_crawl_page_results_is_noindex;
            ALTER TABLE dbo.crawl_page_results DROP CONSTRAINT DF_crawl_page_results_is_nofollow;
            ALTER TABLE dbo.crawl_page_results DROP CONSTRAINT DF_crawl_page_results_robots_allowed;
            ALTER TABLE dbo.crawl_page_results DROP CONSTRAINT DF_crawl_page_results_robots_policy_status;
            ALTER TABLE dbo.crawl_page_results DROP CONSTRAINT DF_crawl_page_results_robots_decision;
            ALTER TABLE dbo.crawl_page_results DROP CONSTRAINT DF_crawl_page_results_discovery_source;

            ALTER TABLE dbo.crawl_page_results DROP COLUMN x_robots_tag;
            ALTER TABLE dbo.crawl_page_results DROP COLUMN effective_robots;
            ALTER TABLE dbo.crawl_page_results DROP COLUMN is_noindex;
            ALTER TABLE dbo.crawl_page_results DROP COLUMN is_nofollow;
            ALTER TABLE dbo.crawl_page_results DROP COLUMN robots_allowed;
            ALTER TABLE dbo.crawl_page_results DROP COLUMN robots_policy_status;
            ALTER TABLE dbo.crawl_page_results DROP COLUMN robots_decision;
            ALTER TABLE dbo.crawl_page_results DROP COLUMN discovery_source;

            ALTER TABLE dbo.crawl_queue DROP CONSTRAINT DF_crawl_queue_discovery_source;
            ALTER TABLE dbo.crawl_queue DROP COLUMN discovery_source;
            """);
    }
}
