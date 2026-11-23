using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AISEO.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TenantOwnershipAndIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_licenses_sites_site_id",
                table: "licenses");

            migrationBuilder.DropIndex(
                name: "IX_sites_normalized_domain",
                table: "sites");

            migrationBuilder.DropIndex(
                name: "IX_licenses_site_id",
                table: "licenses");

            migrationBuilder.RenameIndex(
                name: "IX_tenants_slug",
                table: "tenants",
                newName: "UX_tenants_slug");

            migrationBuilder.RenameIndex(
                name: "IX_tenant_user_tenant_id_user_id",
                table: "tenant_user",
                newName: "UX_tenant_user_tenant_user");

            migrationBuilder.RenameIndex(
                name: "IX_licenses_tenant_id_status",
                table: "licenses",
                newName: "IX_licenses_tenant_status");

            migrationBuilder.RenameIndex(
                name: "IX_licenses_key_hash",
                table: "licenses",
                newName: "UX_licenses_key_hash");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_sites_tenant_id_id",
                table: "sites",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_tenants_parent_tenant_id",
                table: "tenants",
                column: "parent_tenant_id");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tenants_parent_not_self",
                table: "tenants",
                sql: "[parent_tenant_id] IS NULL OR [parent_tenant_id] <> [id]");

            migrationBuilder.CreateIndex(
                name: "UX_sites_normalized_domain",
                table: "sites",
                column: "normalized_domain",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_licenses_tenant_id_site_id",
                table: "licenses",
                columns: new[] { "tenant_id", "site_id" });

            migrationBuilder.AddForeignKey(
                name: "FK_licenses_sites_tenant_id_site_id",
                table: "licenses",
                columns: new[] { "tenant_id", "site_id" },
                principalTable: "sites",
                principalColumns: new[] { "tenant_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_tenants_tenants_parent_tenant_id",
                table: "tenants",
                column: "parent_tenant_id",
                principalTable: "tenants",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_licenses_sites_tenant_id_site_id",
                table: "licenses");

            migrationBuilder.DropForeignKey(
                name: "FK_tenants_tenants_parent_tenant_id",
                table: "tenants");

            migrationBuilder.DropIndex(
                name: "IX_tenants_parent_tenant_id",
                table: "tenants");

            migrationBuilder.DropCheckConstraint(
                name: "CK_tenants_parent_not_self",
                table: "tenants");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_sites_tenant_id_id",
                table: "sites");

            migrationBuilder.DropIndex(
                name: "UX_sites_normalized_domain",
                table: "sites");

            migrationBuilder.DropIndex(
                name: "IX_licenses_tenant_id_site_id",
                table: "licenses");

            migrationBuilder.RenameIndex(
                name: "UX_tenants_slug",
                table: "tenants",
                newName: "IX_tenants_slug");

            migrationBuilder.RenameIndex(
                name: "UX_tenant_user_tenant_user",
                table: "tenant_user",
                newName: "IX_tenant_user_tenant_id_user_id");

            migrationBuilder.RenameIndex(
                name: "UX_licenses_key_hash",
                table: "licenses",
                newName: "IX_licenses_key_hash");

            migrationBuilder.RenameIndex(
                name: "IX_licenses_tenant_status",
                table: "licenses",
                newName: "IX_licenses_tenant_id_status");

            migrationBuilder.CreateIndex(
                name: "IX_sites_normalized_domain",
                table: "sites",
                column: "normalized_domain");

            migrationBuilder.CreateIndex(
                name: "IX_licenses_site_id",
                table: "licenses",
                column: "site_id");

            migrationBuilder.AddForeignKey(
                name: "FK_licenses_sites_site_id",
                table: "licenses",
                column: "site_id",
                principalTable: "sites",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
