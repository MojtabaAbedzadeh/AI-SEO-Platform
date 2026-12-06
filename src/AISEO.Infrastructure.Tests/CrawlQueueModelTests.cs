using AISEO.Domain.Entities;
using AISEO.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace AISEO.Infrastructure.Tests;

public sealed class CrawlQueueModelTests
{
    [Fact]
    public void CrawlQueueEntryMapsToTenantScopedTableWithClaimIndexes()
    {
        var tenantContext = new TenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        using var db = new AppDbContext(options, tenantContext);
        var model = db.GetService<IDesignTimeModel>().Model;
        var entity = model.FindEntityType(typeof(CrawlQueueEntry));

        Assert.NotNull(entity);
        Assert.Equal("crawl_queue", entity!.GetTableName());
        Assert.NotNull(entity.FindProperty(nameof(CrawlQueueEntry.TenantId)));
        Assert.NotNull(entity.FindProperty(nameof(CrawlQueueEntry.SiteId)));
        Assert.NotNull(entity.FindProperty(nameof(CrawlQueueEntry.DiscoverySource)));
        Assert.Equal("seed", entity.FindProperty(nameof(CrawlQueueEntry.DiscoverySource))!.GetDefaultValue());
        Assert.False(entity.FindProperty(nameof(CrawlQueueEntry.CrawlRunId))!.IsNullable);
        Assert.Contains(entity.GetForeignKeys(), foreignKey =>
            foreignKey.IsRequired &&
            foreignKey.Properties.Select(property => property.Name)
                .SequenceEqual(new[]
                {
                    nameof(CrawlQueueEntry.TenantId),
                    nameof(CrawlQueueEntry.SiteId),
                    nameof(CrawlQueueEntry.CrawlRunId)
                }));
        Assert.Contains(entity.GetIndexes(), index =>
            index.Properties.Select(property => property.Name)
                .SequenceEqual(new[]
                {
                    nameof(CrawlQueueEntry.SiteId),
                    nameof(CrawlQueueEntry.CrawlRunId),
                    nameof(CrawlQueueEntry.NormalizedUrl)
                }) && index.IsUnique);
        Assert.Contains(entity.GetIndexes(), index =>
            index.Properties.Select(property => property.Name)
                .SequenceEqual(new[]
                {
                    nameof(CrawlQueueEntry.TenantId),
                    nameof(CrawlQueueEntry.Status),
                    nameof(CrawlQueueEntry.AvailableAt)
                }));
        Assert.Contains(entity.GetIndexes(), index =>
            index.Properties.Select(property => property.Name)
                .SequenceEqual(new[]
                {
                    nameof(CrawlQueueEntry.TenantId),
                    nameof(CrawlQueueEntry.SiteId),
                    nameof(CrawlQueueEntry.CrawlRunId)
                }));
        Assert.DoesNotContain(entity.GetIndexes(), index =>
            index.Properties.Select(property => property.Name)
                .SequenceEqual(new[]
                {
                    nameof(CrawlQueueEntry.TenantId),
                    nameof(CrawlQueueEntry.SiteId)
                }));

        var runEntity = model.FindEntityType(typeof(CrawlRun));
        Assert.NotNull(runEntity);
        var crawlRunEntity = runEntity!;
        Assert.Equal("crawl_runs", crawlRunEntity.GetTableName());
        Assert.Contains(crawlRunEntity.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_crawl_runs_status" &&
            constraint.Sql.Contains("completed_with_errors", StringComparison.Ordinal));
        Assert.Contains(crawlRunEntity.GetIndexes(), index =>
            index.IsUnique &&
            index.GetFilter() == "[status] IN (N'queued', N'running')" &&
            index.Properties.Select(property => property.Name)
                .SequenceEqual(new[]
                {
                    nameof(CrawlRun.TenantId),
                    nameof(CrawlRun.SiteId)
                }));
    }

    [Fact]
    public async Task CrawlRunQueryFilterReturnsOnlyCurrentTenantRuns()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var tenantContext = new TenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using (var seed = new AppDbContext(options, tenantContext))
        {
            seed.CrawlRuns.AddRange(
                new CrawlRun
                {
                    TenantId = tenantA,
                    SiteId = Guid.NewGuid(),
                    Status = "completed"
                },
                new CrawlRun
                {
                    TenantId = tenantB,
                    SiteId = Guid.NewGuid(),
                    Status = "running"
                });
            await seed.SaveChangesAsync();
        }

        tenantContext.Set(tenantA);
        await using var scoped = new AppDbContext(options, tenantContext);
        var visible = await scoped.CrawlRuns.ToListAsync();

        Assert.Single(visible);
        Assert.Equal(tenantA, visible[0].TenantId);
    }

    [Fact]
    public async Task CrawlQueueQueryFilterReturnsOnlyCurrentTenantEntries()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var siteA = Guid.NewGuid();
        var siteB = Guid.NewGuid();
        var tenantContext = new TenantContext();
        var runA = Guid.NewGuid();
        var runB = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using (var seed = new AppDbContext(options, tenantContext))
        {
            seed.CrawlRuns.AddRange(
                new CrawlRun { Id = runA, TenantId = tenantA, SiteId = siteA, Status = "queued" },
                new CrawlRun { Id = runB, TenantId = tenantB, SiteId = siteB, Status = "queued" });
            seed.CrawlQueueEntries.AddRange(
                new CrawlQueueEntry
                {
                    TenantId = tenantA,
                    SiteId = siteA,
                    CrawlRunId = runA,
                    Url = "https://a.example/",
                    NormalizedUrl = "https://a.example/"
                },
                new CrawlQueueEntry
                {
                    TenantId = tenantB,
                    SiteId = siteB,
                    CrawlRunId = runB,
                    Url = "https://b.example/",
                    NormalizedUrl = "https://b.example/"
                });
            await seed.SaveChangesAsync();
        }

        tenantContext.Set(tenantA);
        await using var scoped = new AppDbContext(options, tenantContext);

        var visible = await scoped.CrawlQueueEntries.ToListAsync();

        Assert.Single(visible);
        Assert.Equal(tenantA, visible[0].TenantId);
    }

    [Fact]
    public async Task CrawlQueueIsInvisibleWithoutValidatedTenantContext()
    {
        var tenantId = Guid.NewGuid();
        var tenantContext = new TenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        var siteId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        await using (var seed = new AppDbContext(options, tenantContext))
        {
            seed.CrawlRuns.Add(new CrawlRun
            {
                Id = runId,
                TenantId = tenantId,
                SiteId = siteId,
                Status = "queued"
            });
            seed.CrawlQueueEntries.Add(new CrawlQueueEntry
            {
                TenantId = tenantId,
                SiteId = siteId,
                CrawlRunId = runId,
                Url = "https://example.com/",
                NormalizedUrl = "https://example.com/"
            });
            await seed.SaveChangesAsync();
        }

        await using var unscoped = new AppDbContext(options, tenantContext);
        Assert.Empty(await unscoped.CrawlQueueEntries.ToListAsync());
    }
}
