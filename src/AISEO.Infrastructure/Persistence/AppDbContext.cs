
using AISEO.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace AISEO.Infrastructure.Persistence;

public sealed class AppDbContext(
    DbContextOptions<AppDbContext> options,
    TenantContext tenantContext)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<TenantMembership> TenantMemberships => Set<TenantMembership>();
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<License> Licenses => Set<License>();
    public DbSet<CrawlQueueEntry> CrawlQueueEntries => Set<CrawlQueueEntry>();
    public DbSet<CrawlRun> CrawlRuns => Set<CrawlRun>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // ASP.NET Core Identity
        builder.Entity<ApplicationUser>(e =>
        {
            e.ToTable("AspNetUsers");
            e.Property(x => x.DisplayName)
                .HasColumnName("DisplayName")
                .HasMaxLength(180)
                .IsRequired();

            e.Property(x => x.Status)
                .HasColumnName("Status")
                .HasMaxLength(24)
                .IsRequired();
        });

        builder.Entity<IdentityRole<Guid>>().ToTable("AspNetRoles");
        builder.Entity<IdentityUserRole<Guid>>().ToTable("AspNetUserRoles");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("AspNetUserClaims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("AspNetUserLogins");
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("AspNetRoleClaims");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("AspNetUserTokens");

        // Tenants
        builder.Entity<Tenant>(e =>
        {
            e.ToTable("tenants", table =>
            {
                table.HasCheckConstraint(
                    "CK_tenants_parent_not_self",
                    "[parent_tenant_id] IS NULL OR [parent_tenant_id] <> [id]");
            });

            e.HasKey(x => x.Id);

            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.ParentTenantId).HasColumnName("parent_tenant_id");
            e.Property(x => x.TenantType).HasColumnName("tenant_type").HasMaxLength(24).IsRequired();
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(180).IsRequired();
            e.Property(x => x.Slug).HasColumnName("slug").HasMaxLength(100).IsRequired();
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(24).IsRequired();
            e.Property(x => x.Locale).HasColumnName("locale").HasMaxLength(12).IsRequired();
            e.Property(x => x.TimeZone).HasColumnName("timezone").HasMaxLength(64).IsRequired();
            e.Property(x => x.SettingsJson).HasColumnName("settings").HasColumnType("nvarchar(max)").IsRequired();
            e.Property(x => x.CreatedAt).HasColumnName("created_at");

            e.HasIndex(x => x.Slug)
                .IsUnique()
                .HasDatabaseName("UX_tenants_slug");

            e.HasIndex(x => x.ParentTenantId)
                .HasDatabaseName("IX_tenants_parent_tenant_id");

            e.HasOne<Tenant>()
                .WithMany()
                .HasForeignKey(x => x.ParentTenantId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // Tenant Memberships
        builder.Entity<TenantMembership>(e =>
        {
            e.ToTable("tenant_user");
            e.HasKey(x => x.Id);

            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.Role).HasColumnName("role").HasMaxLength(40).IsRequired();
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(24).IsRequired();
            e.Property(x => x.CreatedAt).HasColumnName("created_at");

            e.HasIndex(x => new { x.TenantId, x.UserId })
                .IsUnique()
                .HasDatabaseName("UX_tenant_user_tenant_user");

            e.HasOne<Tenant>()
                .WithMany()
                .HasForeignKey(x => x.TenantId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Sites
        builder.Entity<Site>(e =>
        {
            e.ToTable("sites");
            e.HasKey(x => x.Id);

            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(180).IsRequired();
            e.Property(x => x.CanonicalUrl).HasColumnName("canonical_url").IsRequired();
            e.Property(x => x.NormalizedDomain).HasColumnName("normalized_domain").HasMaxLength(253).IsRequired();
            e.Property(x => x.CmsType).HasColumnName("cms_type").HasMaxLength(40).IsRequired();
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(24).IsRequired();
            e.Property(x => x.SettingsJson).HasColumnName("settings").HasColumnType("nvarchar(max)").IsRequired();
            e.Property(x => x.CreatedAt).HasColumnName("created_at");

            e.HasIndex(x => x.TenantId)
                .HasDatabaseName("IX_sites_tenant_id");

            // Required as the principal key for the composite License FK.
            e.HasAlternateKey(x => new { x.TenantId, x.Id })
                .HasName("AK_sites_tenant_id_id");

            // One normalized domain can belong to only one site.
            e.HasIndex(x => x.NormalizedDomain)
                .IsUnique()
                .HasDatabaseName("UX_sites_normalized_domain");

            e.HasQueryFilter(x =>
                tenantContext.TenantId != null &&
                x.TenantId == tenantContext.TenantId);

            e.HasOne<Tenant>()
                .WithMany()
                .HasForeignKey(x => x.TenantId)
                .OnDelete(DeleteBehavior.Restrict);
        });


        // Crawl run history
        builder.Entity<CrawlRun>(e =>
        {
            e.ToTable("crawl_runs", table =>
                table.HasCheckConstraint(
                    "CK_crawl_runs_status",
                    "[status] IN (N'queued', N'running', N'completed', N'completed_with_errors', N'failed')"));
            e.HasKey(x => x.Id);

            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.SiteId).HasColumnName("site_id");
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(24).IsRequired();
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.StartedAt).HasColumnName("started_at");
            e.Property(x => x.CompletedAt).HasColumnName("completed_at");

            e.HasAlternateKey(x => new { x.TenantId, x.SiteId, x.Id })
                .HasName("AK_crawl_runs_tenant_site_id");

            e.HasIndex(x => new { x.TenantId, x.SiteId })
                .IsUnique()
                .HasFilter("[status] IN (N'queued', N'running')")
                .HasDatabaseName("UX_crawl_runs_one_active_per_site");

            e.HasIndex(x => new { x.TenantId, x.SiteId, x.CreatedAt })
                .HasDatabaseName("IX_crawl_runs_tenant_site_created_at");

            e.HasIndex(x => new { x.TenantId, x.Status, x.CreatedAt })
                .HasDatabaseName("IX_crawl_runs_tenant_status_created_at");

            e.HasQueryFilter(x =>
                tenantContext.TenantId != null &&
                x.TenantId == tenantContext.TenantId);

            e.HasOne<Site>()
                .WithMany()
                .HasForeignKey(x => new { x.TenantId, x.SiteId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id })
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_crawl_runs_sites");
        });

        // Durable crawl queue
        builder.Entity<CrawlQueueEntry>(e =>
        {
            e.ToTable("crawl_queue");
            e.HasKey(x => x.Id);

            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.SiteId).HasColumnName("site_id");
            e.Property(x => x.CrawlRunId).HasColumnName("crawl_run_id").IsRequired();
            e.Property(x => x.Url).HasColumnName("url").HasMaxLength(2048).IsRequired();
            e.Property(x => x.NormalizedUrl).HasColumnName("normalized_url").HasMaxLength(2048).IsRequired();
            e.Property(x => x.DiscoveredFromUrl).HasColumnName("discovered_from_url").HasMaxLength(2048);
            e.Property(x => x.DiscoverySource).HasColumnName("discovery_source").HasMaxLength(32).HasDefaultValue("seed").IsRequired();
            e.Property(x => x.Depth).HasColumnName("depth");
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(24).IsRequired();
            e.Property(x => x.AttemptCount).HasColumnName("attempt_count");
            e.Property(x => x.AvailableAt).HasColumnName("available_at");
            e.Property(x => x.LeaseToken).HasColumnName("lease_token").HasMaxLength(64);
            e.Property(x => x.LeaseExpiresAt).HasColumnName("lease_expires_at");
            e.Property(x => x.LastErrorCode).HasColumnName("last_error_code").HasMaxLength(64);
            e.Property(x => x.LastErrorMessage).HasColumnName("last_error_message").HasMaxLength(2000);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.StartedAt).HasColumnName("started_at");
            e.Property(x => x.CompletedAt).HasColumnName("completed_at");

            e.HasIndex(x => new { x.SiteId, x.CrawlRunId, x.NormalizedUrl })
                .IsUnique()
                .HasDatabaseName("UX_crawl_queue_site_run_url");

            e.HasIndex(x => new { x.TenantId, x.SiteId, x.CrawlRunId })
                .HasDatabaseName("IX_crawl_queue_tenant_site_crawl_run");

            e.HasIndex(x => new { x.TenantId, x.CrawlRunId, x.Status })
                .HasDatabaseName("IX_crawl_queue_tenant_run_status");
            e.HasIndex(x => new { x.TenantId, x.Status, x.AvailableAt })
                .HasDatabaseName("IX_crawl_queue_claim");
            e.HasIndex(x => new { x.Status, x.LeaseExpiresAt })
                .HasDatabaseName("IX_crawl_queue_expired_lease");

            e.HasQueryFilter(x =>
                tenantContext.TenantId != null &&
                x.TenantId == tenantContext.TenantId);

            e.HasOne<Site>()
                .WithMany()
                .HasForeignKey(x => new { x.TenantId, x.SiteId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id })
                .OnDelete(DeleteBehavior.Cascade);

            e.HasOne<CrawlRun>()
                .WithMany()
                .HasForeignKey(x => new { x.TenantId, x.SiteId, x.CrawlRunId })
                .HasPrincipalKey(x => new { x.TenantId, x.SiteId, x.Id })
                .OnDelete(DeleteBehavior.Restrict)
                .IsRequired()
                .HasConstraintName("FK_crawl_queue_crawl_runs");
        });

        // Licenses
        builder.Entity<License>(e =>
        {
            e.ToTable("licenses");
            e.HasKey(x => x.Id);

            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.SiteId).HasColumnName("site_id");
            e.Property(x => x.KeyHash).HasColumnName("key_hash").IsRequired();
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(24).IsRequired();
            e.Property(x => x.MaxSites).HasColumnName("max_sites");
            e.Property(x => x.StartsAt).HasColumnName("starts_at");
            e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");

            e.HasIndex(x => x.KeyHash)
                .IsUnique()
                .HasDatabaseName("UX_licenses_key_hash");

            e.HasIndex(x => new { x.TenantId, x.Status })
                .HasDatabaseName("IX_licenses_tenant_status");

            e.HasQueryFilter(x =>
                tenantContext.TenantId != null &&
                x.TenantId == tenantContext.TenantId);

            e.HasOne<Tenant>()
                .WithMany()
                .HasForeignKey(x => x.TenantId)
                .OnDelete(DeleteBehavior.Restrict);

            // TenantId + SiteId must reference a site owned by the same tenant.
            // A null SiteId remains valid for licenses not yet assigned to a site.
            e.HasOne<Site>()
                .WithMany()
                .HasForeignKey(x => new { x.TenantId, x.SiteId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
