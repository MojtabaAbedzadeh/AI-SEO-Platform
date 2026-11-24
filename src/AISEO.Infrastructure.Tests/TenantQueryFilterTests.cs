using AISEO.Domain.Entities;
using AISEO.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AISEO.Infrastructure.Tests;

public sealed class TenantQueryFilterTests
{
    [Fact]
    public async Task Sites_AreHidden_WhenTenantContextIsNotSet()
    {
        var (db, _) = CreateContext();
        db.Sites.Add(CreateSite(Guid.NewGuid(), "tenant-a.example"));
        await db.SaveChangesAsync();

        var sites = await db.Sites.AsNoTracking().ToListAsync();

        Assert.Empty(sites);
    }

    [Fact]
    public async Task Sites_AreIsolated_BetweenTenants()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var (db, tenantContext) = CreateContext();

        db.Sites.AddRange(
            CreateSite(tenantA, "tenant-a.example"),
            CreateSite(tenantB, "tenant-b.example"));
        await db.SaveChangesAsync();

        tenantContext.Set(tenantA);
        var tenantASites = await db.Sites.AsNoTracking().ToListAsync();

        tenantContext.Set(tenantB);
        var tenantBSites = await db.Sites.AsNoTracking().ToListAsync();

        Assert.Single(tenantASites);
        Assert.Equal("tenant-a.example", tenantASites[0].NormalizedDomain);
        Assert.Single(tenantBSites);
        Assert.Equal("tenant-b.example", tenantBSites[0].NormalizedDomain);
    }

    [Fact]
    public async Task Licenses_AreIsolated_BetweenTenants()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var (db, tenantContext) = CreateContext();

        db.Licenses.AddRange(
            CreateLicense(tenantA, "hash-a"),
            CreateLicense(tenantB, "hash-b"));
        await db.SaveChangesAsync();

        tenantContext.Set(tenantA);
        var licenses = await db.Licenses.AsNoTracking().ToListAsync();

        Assert.Single(licenses);
        Assert.Equal("hash-a", licenses[0].KeyHash);
    }

    [Fact]
    public async Task ClearingTenantContext_FailsClosed()
    {
        var tenantId = Guid.NewGuid();
        var (db, tenantContext) = CreateContext();

        db.Sites.Add(CreateSite(tenantId, "tenant.example"));
        await db.SaveChangesAsync();

        tenantContext.Set(tenantId);
        Assert.Single(await db.Sites.AsNoTracking().ToListAsync());

        tenantContext.Clear();
        Assert.Empty(await db.Sites.AsNoTracking().ToListAsync());
    }

    private static (AppDbContext Db, TenantContext TenantContext) CreateContext()
    {
        var tenantContext = new TenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"tenant-tests-{Guid.NewGuid():N}")
            .Options;

        return (new AppDbContext(options, tenantContext), tenantContext);
    }

    private static Site CreateSite(Guid tenantId, string domain) => new()
    {
        TenantId = tenantId,
        Name = domain,
        CanonicalUrl = $"https://{domain}",
        NormalizedDomain = domain,
        CmsType = "wordpress",
        Status = "pending"
    };

    private static License CreateLicense(Guid tenantId, string keyHash) => new()
    {
        TenantId = tenantId,
        KeyHash = keyHash,
        Status = "active"
    };
}
