# Durable crawl worker

The worker consumes `dbo.crawl_queue` directly from SQL Server. It does not use Redis.

## Processing loop

- Enumerate active tenants from the control-plane `dbo.tenants` table.
- Create a separate DI scope and `TenantContext` for each tenant.
- Open a SQL connection, set `SESSION_CONTEXT(N'tenant_id')`, and claim one eligible row using `UPDLOCK`, `READPAST` and `ROWLOCK`.
- Claims include pending rows whose `available_at` has arrived and leased rows whose lease has expired.
- Every claim receives a random lease token and an expiry. Completion and retry updates require the same token, preventing a stale worker from overwriting a newer claim.
- Mark the associated crawl run as running and record its start time.
- Clear SQL session context before closing the connection. If cleanup fails, clear the SqlClient pool.
- Fetch and cache robots.txt per origin; skip disallowed queue items before requesting their page.
- Discover same-origin sitemap URLs from robots.txt and conventional sitemap paths, then enqueue policy-allowed sitemap URLs within configured limits.
- Fetch pages using the pinned, DNS-validated crawler HTTP transport and parse HTML plus Meta Robots/X-Robots-Tag directives.
- Persist the page result and SEO score for the queue item.
- Replace normalized child snapshots for headings, links, images, alternate languages and JSON-LD inside a SQL transaction.
- Enqueue same-origin links only when both robots.txt and page-level/link-level nofollow policy permit them; record seed, html_link and sitemap discovery sources.
- Persist raw/effective robots directives, robots decision/status, and discovery source with page results.
- Retry transient failures with exponential backoff, capped at 15 minutes. Non-retryable HTTP 4xx and unsafe-target rejections are terminal.
- When no pending or leased queue items remain, finalize the run as completed, completed-with-errors or failed.

Each new crawl run has its own queue rows and page results. Re-crawling the same normalized URL therefore does not overwrite the previous run's page snapshot.

## Configuration

Set the same SQL Server connection string used by the API under `ConnectionStrings:DefaultConnection`. Optional settings:

```json
{
  "CrawlWorker": {
    "PollIntervalSeconds": 3,
    "LeaseDurationSeconds": 120,
    "MaxAttempts": 5,
    "MaxDepth": 5,
    "MaxPagesPerSite": 500,
    "UserAgent": "AISEO-Crawler"
  }
}
```

The HTTP transport defaults to a 30-second request timeout, below the default 120-second lease. Long-running fetches are not heartbeat-renewed yet. The page-count limit is enforced within each crawl run.

## Storage and history

- `crawl_page_results` is managed by a SQL-only EF migration and written through parameterized SQL. It has one current result per queue item.
- Normalized child tables are also SQL-managed and carry tenant ownership with composite foreign keys to the parent result.
- `crawl_runs` is mapped as an EF entity and has a filtered unique index preventing concurrent active runs for the same site.
- SQL Server RLS protects the run table and every other tenant-owned crawl table.

The API exposes run summaries at `GET /api/v1/sites/{siteId}/crawls`. Page results can be filtered by `crawlRunId`.

## Current boundaries

The worker processes one item per active tenant per poll cycle. Per-host throttling, lease renewal and configurable parallel worker limits remain follow-up work. Robots.txt, sitemap discovery and page-level crawl directives are implemented; see ROBOTS_SITEMAP_CRAWLING_FA.md. The customer dashboard can compare two historical runs by page-level SEO score and by issue-code changes on pages successfully analyzed in both runs. It does not yet produce arbitrary HTML/content diffs or compare issues on pages that were not analyzed in both runs.

Run:

```powershell
dotnet build src/AISEO.Worker/AISEO.Worker.csproj --configuration Release
dotnet test src/AISEO.SqlServer.IntegrationTests/AISEO.SqlServer.IntegrationTests.csproj --configuration Release
```

Use only a disposable SQL Server instance for integration tests. Never run migration tests against production.
