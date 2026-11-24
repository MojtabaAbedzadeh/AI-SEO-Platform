using AISEO.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AISEO.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261124180000_AddSeoScoringResults")]
public sealed class AddSeoScoringResults : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE dbo.crawl_page_results
            ADD
                seo_score decimal(5,2) NULL,
                seo_coverage_percent int NOT NULL
                    CONSTRAINT DF_crawl_page_results_seo_coverage_percent DEFAULT (0),
                seo_scoring_version nvarchar(20) NOT NULL
                    CONSTRAINT DF_crawl_page_results_seo_scoring_version DEFAULT (N'1.0.0'),
                seo_score_json nvarchar(max) NOT NULL
                    CONSTRAINT DF_crawl_page_results_seo_score_json DEFAULT (N'{}'),
                CONSTRAINT CK_crawl_page_results_seo_score
                    CHECK (seo_score IS NULL OR seo_score BETWEEN 0 AND 100),
                CONSTRAINT CK_crawl_page_results_seo_coverage
                    CHECK (seo_coverage_percent BETWEEN 0 AND 100),
                CONSTRAINT CK_crawl_page_results_seo_score_json
                    CHECK (ISJSON(seo_score_json) = 1);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE dbo.crawl_page_results
                DROP CONSTRAINT CK_crawl_page_results_seo_score_json,
                DROP CONSTRAINT CK_crawl_page_results_seo_coverage,
                DROP CONSTRAINT CK_crawl_page_results_seo_score,
                DROP CONSTRAINT DF_crawl_page_results_seo_score_json,
                DROP CONSTRAINT DF_crawl_page_results_seo_scoring_version,
                DROP CONSTRAINT DF_crawl_page_results_seo_coverage_percent;

            ALTER TABLE dbo.crawl_page_results
                DROP COLUMN
                    seo_score,
                    seo_coverage_percent,
                    seo_scoring_version,
                    seo_score_json;
            """);
    }
}
