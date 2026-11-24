# Durable crawl queue foundation

This change introduces the first SQL-backed crawl queue record and a tenant-scoped API operation to enqueue a site's start URL.

## Queue record

Each row stores:
- Tenant and site ownership.
- Original and normalized URL, discovery source and depth.
- State, attempt count and next eligible time.
- Lease token and expiry fields for the upcoming worker-claim implementation.
- Last error and lifecycle timestamps.

A unique index on (site_id, normalized_url) prevents duplicate URL records for a site. Claim and expired-lease indexes prepare efficient worker leasing.

## API

`POST /api/v1/sites/{siteId}/crawl`

Requires authentication, a validated tenant and the `X-Tenant-ID` header. Returns HTTP 202 with the queue entry identifier. Repeated requests while the start URL is pending or leased return the existing entry rather than adding a duplicate.

## Migration and security

After pulling this branch, generate and inspect the EF Core migration:

```powershell
dotnet ef migrations add AddDurableCrawlQueue --project src/AISEO.Infrastructure/AISEO.Infrastructure.csproj --startup-project src/AISEO.Api/AISEO.Api.csproj --context AppDbContext --output-dir Persistence/Migrations
```

The migration must create `dbo.crawl_queue`, its unique and claim indexes, a composite foreign key (tenant_id, site_id) to sites (tenant_id, id), and tenant-isolation RLS filter/block predicates using the existing `security.fn_tenant_access` function. Do not apply a migration that omits the RLS policy.

Apply only to a disposable development database first:

```powershell
dotnet ef database update --project src/AISEO.Infrastructure/AISEO.Infrastructure.csproj --startup-project src/AISEO.Api/AISEO.Api.csproj --context AppDbContext
```

## Scope boundary

This is the durable enqueue foundation, not yet an end-to-end crawler. Worker leasing/claiming, retries, stale-lease recovery, robots.txt, sitemap discovery, per-host throttling and page-result persistence are the next implementation steps. The worker must establish and clear SQL SESSION_CONTEXT per tenant before it reads or updates tenant-owned queue rows.
