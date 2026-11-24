using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AISEO.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDurableCrawlQueue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "crawl_queue",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    site_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    url = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    normalized_url = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    discovered_from_url = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    depth = table.Column<int>(type: "int", nullable: false),
                    status = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    attempt_count = table.Column<int>(type: "int", nullable: false),
                    available_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    lease_token = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    lease_expires_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    last_error_code = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    last_error_message = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_crawl_queue", x => x.id);
                    table.ForeignKey(
                        name: "FK_crawl_queue_sites_tenant_id_site_id",
                        columns: x => new { x.tenant_id, x.site_id },
                        principalTable: "sites",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_crawl_queue_claim",
                table: "crawl_queue",
                columns: new[] { "tenant_id", "status", "available_at" });

            migrationBuilder.CreateIndex(
                name: "IX_crawl_queue_expired_lease",
                table: "crawl_queue",
                columns: new[] { "status", "lease_expires_at" });

            migrationBuilder.CreateIndex(
                name: "IX_crawl_queue_tenant_id_site_id",
                table: "crawl_queue",
                columns: new[] { "tenant_id", "site_id" });

            migrationBuilder.CreateIndex(
                name: "UX_crawl_queue_site_url",
                table: "crawl_queue",
                columns: new[] { "site_id", "normalized_url" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "crawl_queue");
        }
    }
}
