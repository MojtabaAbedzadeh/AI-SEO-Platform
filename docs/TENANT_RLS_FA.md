# SQL Server tenant row-level security

The active SQL Server migration chain applies database-enforced tenant isolation to these tenant-owned data tables:
- `dbo.sites`
- `dbo.licenses`
- `dbo.crawl_queue`
- `dbo.crawl_page_results`
- `dbo.crawl_page_headings`
- `dbo.crawl_page_links`
- `dbo.crawl_page_images`
- `dbo.crawl_page_alternate_languages`
- `dbo.crawl_page_structured_data`
- `dbo.crawl_runs`

Each table receives five predicates: one FILTER predicate and four BLOCK predicates for insert, update and delete operations. The current integration test expects 50 predicates across 10 tables.

The control-plane tables `dbo.tenants`, `dbo.tenant_user` and ASP.NET Identity tables are intentionally not covered by this policy. TenantResolutionMiddleware must read and validate active membership before setting SQL SESSION_CONTEXT; filtering the membership table with the same tenant context would create a bootstrap/circular dependency.

## Predicate behavior

`security.fn_tenant_access` compares each row's `tenant_id` to `SESSION_CONTEXT(N'tenant_id')`. A missing or invalid context matches no rows.

Each protected table receives:
- A FILTER predicate to hide rows outside the active tenant.
- AFTER INSERT and AFTER UPDATE block predicates to reject rows written under another tenant.
- BEFORE UPDATE and BEFORE DELETE block predicates to prevent ownership changes and cross-tenant mutations.

## Apply order

The active migration chain creates the durable queue before applying its RLS predicates. Subsequent migrations add page-result, normalized child-table and crawl-run predicates only after those tables exist.

Do not apply this migration to production until:
1. The SQL Server integration test passes against a disposable database and confirms all 50 predicates.
2. The generated migration list confirms each tenant-owned table is created before its predicates are added.
3. The application SQL principal has only the permissions it needs and cannot alter/drop the security policy or predicate function.

The migration does not enable RLS on control-plane membership tables. This is deliberate, not an omission.
