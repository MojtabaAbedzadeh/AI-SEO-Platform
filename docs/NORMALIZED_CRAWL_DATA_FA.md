# Normalized crawl page data

Migration `20261124160000_NormalizeCrawlPageData` stores the repeated SEO elements extracted by `HtmlPageParser` in tenant-isolated child tables.

## Tables

- `crawl_page_results`: one current result per crawl queue item. The result's stable ID is reused when that queue item is crawled again.
- `crawl_page_headings`: ordered H1-H6 heading elements.
- `crawl_page_links`: ordered links, anchor text, rel value, internal/external classification and nofollow flag.
- `crawl_page_images`: image URL, alt text and whether the alt attribute exists.
- `crawl_page_alternate_languages`: hreflang language and resolved URL.
- `crawl_page_structured_data`: each valid JSON-LD block and its extracted schema types.

Every child row carries `tenant_id` and references the parent with the composite foreign key `(tenant_id, page_result_id)`. Each child table has the same five SQL Server Row-Level Security predicates as the other tenant-owned data tables.

## Worker write behavior

After a page result is inserted or updated, the worker replaces all normalized child rows for that page result inside one SQL transaction. It first verifies that the queue item is still leased with the same lease token. A lost lease causes the normalized write to be skipped. A database error rolls back the entire child-data replacement, so a retry cannot leave a partially refreshed set of headings, links, images, alternate languages or structured data.

The page result ID remains stable across retries and later re-crawls of the same queue row. Child row IDs are regenerated because the child collection is a current snapshot, not a historical event stream.

## Scope and history

Each queue entry belongs to a crawl run. A new run creates new queue entries, so the latest page result for each queue entry remains a stable snapshot for that execution and does not overwrite the same URL's result from a previous run. The crawl-run history API exposes run-level counts and average SEO scores.

The current API does not yet calculate page-by-page differences or historical SEO trend deltas. Those comparisons can be added on top of the run-scoped page results without changing the existing snapshots.

The crawl-run migration adds EF entity mappings for `CrawlRun` and `CrawlQueueEntry.CrawlRunId`, and the EF model snapshot is updated accordingly. The normalized child tables remain SQL-managed and do not have EF entity mappings.

## Validation

Run against a disposable SQL Server:

```powershell
$env:AISEO_TEST_SQLSERVER = "Server=localhost,14333;User ID=sa;Password=<local-test-password>;Encrypt=True;TrustServerCertificate=True;"
dotnet test src/AISEO.SqlServer.IntegrationTests/AISEO.SqlServer.IntegrationTests.csproj --configuration Release
dotnet build src/AISEO.Worker/AISEO.Worker.csproj --configuration Release
```

The real-migration integration test verifies 45 RLS predicates over nine tenant-owned tables, per-tenant visibility, cross-tenant child-row write blocking and rollback of this migration.
