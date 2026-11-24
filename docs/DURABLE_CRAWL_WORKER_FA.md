# Durable crawl worker

The worker consumes `dbo.crawl_queue` directly from SQL Server. It does not use Redis.

## Processing loop

- Enumerate active tenants from the control-plane `dbo.tenants` table.
- Create a separate DI scope and `TenantContext` for each tenant.
- Open a SQL connection, set `SESSION_CONTEXT(N'tenant_id')`, and claim one eligible row using `UPDLOCK`, `READPAST` and `ROWLOCK`.
- Claims include pending rows whose `available_at` has arrived and leased rows whose lease has expired.
- Every claim receives a random lease token and an expiry. Completion and retry updates require the same token, preventing a stale worker from overwriting a newer claim.
- Clear SQL session context before closing the connection. If cleanup fails, clear the SqlClient pool.
- Fetch using the pinned, DNS-validated crawler HTTP transport and parse HTML using the existing parser.
- Persist structured page signals and the full parser result JSON to `dbo.crawl_page_results`.
- Enqueue same-origin, non-nofollow links up to configured depth and page-count limits.
- Retry transient failures with exponential backoff, capped at 15 minutes. Non-retryable HTTP 4xx and unsafe-target rejections are terminal.

## Configuration

Set the same SQL Server connection string used by the API under `ConnectionStrings:DefaultConnection`. Optional settings:

```json
{
  "CrawlWorker": {
    "PollIntervalSeconds": 3,
    "LeaseDurationSeconds": 120,
    "MaxAttempts": 5,
    "MaxDepth": 5,
    "MaxPagesPerSite": 500
  }
}
```

The worker's HTTP transport defaults to a 30-second request timeout, below the default 120-second lease. Long-running fetches are not heartbeat-renewed yet.

## Page result storage

The `crawl_page_results` table is currently managed by a SQL-only EF migration and written through parameterized SQL. It is intentionally not mapped as an EF entity in this first worker slice. The table has a unique result per queue entry and the same tenant RLS filter/block predicates as the other tenant-owned tables.

## Current boundaries

This first worker slice processes one item per active tenant per poll cycle. It persists parsed page signals and JSON, but it does not yet persist normalized child tables for headings, links, images, alternate languages or JSON-LD. Robots.txt, sitemap discovery, per-host throttling, lease renewal, parallel worker limits and operator-facing crawl progress APIs remain follow-up work.

Run:

```powershell
dotnet build src/AISEO.Worker/AISEO.Worker.csproj --configuration Release
dotnet test src/AISEO.SqlServer.IntegrationTests/AISEO.SqlServer.IntegrationTests.csproj --configuration Release
```

Use only a disposable SQL Server instance for integration tests. Never run the migration test against production.
