# Durable crawl queue and run history

The platform uses SQL Server as the durable crawl queue. Every crawl request creates an independent row in `dbo.crawl_runs`, and each queue item is linked to that run through `crawl_run_id`.

## Queue and run records

Each `crawl_queue` row stores:
- Tenant, site and crawl-run ownership.
- Original and normalized URL, discovery source and depth.
- State, attempt count and next eligible time.
- Lease token and expiry fields.
- Last error and lifecycle timestamps.

A unique index on `(site_id, crawl_run_id, normalized_url)` prevents duplicate URLs inside one run while allowing the same URL to be crawled again in a later run. A filtered unique index permits only one active `queued` or `running` crawl run per site.

The history migration backfills existing queue rows into one baseline run per site. It does not discard the current page results. A downgrade is deliberately blocked if repeated run-scoped URLs exist, because restoring the old site-wide unique index would otherwise lose history or fail.

## API

`POST /api/v1/sites/{siteId}/crawl`

Requires authentication, a validated tenant and the `X-Tenant-ID` header. Returns HTTP 202 with the `crawlRunId` and root `crawlQueueEntryId`. If a run is already queued or running for the site, the existing run is returned instead of creating another active run.

`GET /api/v1/sites/{siteId}/crawls`

Returns run status, page counts, successful and failed counts, and average SEO score.

`GET /api/v1/sites/{siteId}/pages?crawlRunId={crawlRunId}`

Returns page results for the selected run. Without `crawlRunId`, the latest run is selected.

## Run lifecycle

- `queued`: accepted and waiting for the worker.
- `running`: at least one queue item is being processed or remains pending.
- `completed`: all queue items completed successfully.
- `completed_with_errors`: the run finished with both successful and failed pages.
- `failed`: every page in the run ended in a terminal failure.

The worker finalizes the run in the same SQL transaction that marks the final queue item complete or failed. Retryable failures keep the run active.

## Tenant isolation

Both `crawl_queue` and `crawl_runs` are tenant-owned. SQL Server Row-Level Security applies filter and block predicates to both tables. EF Core query filters provide a second fail-closed layer for the mapped entities.

Use only a disposable SQL Server database for migration and RLS integration tests.
