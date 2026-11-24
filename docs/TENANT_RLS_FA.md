# SQL Server tenant row-level security

This migration adds database-enforced tenant isolation to the tenant-owned data tables:
- `dbo.sites`
- `dbo.licenses`
- `dbo.crawl_queue`

The control-plane tables `dbo.tenants`, `dbo.tenant_user` and ASP.NET Identity tables are intentionally not covered by this policy. TenantResolutionMiddleware must read and validate active membership before setting SQL SESSION_CONTEXT; filtering the membership table with the same tenant context would create a bootstrap/circular dependency.

## Predicate behavior

`security.fn_tenant_access` compares each row's `tenant_id` to `SESSION_CONTEXT(N'tenant_id')`. A missing or invalid context matches no rows.

Each protected table receives:
- A FILTER predicate to hide rows outside the active tenant.
- AFTER INSERT and AFTER UPDATE block predicates to reject rows written under another tenant.
- BEFORE UPDATE and BEFORE DELETE block predicates to prevent ownership changes and cross-tenant mutations.

## Apply order

The local `AddDurableCrawlQueue` migration must be present and ordered before `ApplyTenantRowLevelSecurity`, because the policy references `dbo.crawl_queue`.

Do not apply this migration to production until:
1. The SQL Server integration test passes against a disposable database.
2. The generated migration list confirms `AddDurableCrawlQueue` precedes `ApplyTenantRowLevelSecurity`.
3. The application SQL principal has only the permissions it needs and cannot alter/drop the security policy or predicate function.

The migration does not enable RLS on control-plane membership tables. This is deliberate, not an omission.
