/*
  SQL Server Row-Level Security for AI SEO Platform.
  Run only after EF Core creates dbo.sites and dbo.licenses.
  Execute as database owner/admin. Runtime app login must not be db_owner/sysadmin.
*/
IF SCHEMA_ID(N'security') IS NULL
    EXEC(N'CREATE SCHEMA security');
GO

CREATE OR ALTER FUNCTION security.fn_tenant_access(@tenant_id uniqueidentifier)
RETURNS TABLE
WITH SCHEMABINDING
AS
RETURN
(
    SELECT 1 AS access_result
    WHERE @tenant_id = TRY_CONVERT(uniqueidentifier, SESSION_CONTEXT(N'tenant_id'))
);
GO

IF EXISTS (SELECT 1 FROM sys.security_policies WHERE name = N'TenantIsolationPolicy')
    DROP SECURITY POLICY security.TenantIsolationPolicy;
GO

CREATE SECURITY POLICY security.TenantIsolationPolicy
ADD FILTER PREDICATE security.fn_tenant_access(tenant_id) ON dbo.sites,
ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.sites AFTER INSERT,
ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.sites BEFORE UPDATE,
ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.sites AFTER UPDATE,
ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.sites BEFORE DELETE,
ADD FILTER PREDICATE security.fn_tenant_access(tenant_id) ON dbo.licenses,
ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.licenses AFTER INSERT,
ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.licenses BEFORE UPDATE,
ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.licenses AFTER UPDATE,
ADD BLOCK PREDICATE security.fn_tenant_access(tenant_id) ON dbo.licenses BEFORE DELETE
WITH (STATE = ON);
GO

/*
  Add equivalent FILTER and BLOCK predicates for every future tenant-owned table:
  subscriptions, invoices, payments, integrations, jobs, ai_usage, audit_runs,
  crawled_pages, seo_issues, keywords, keyword_mappings, change_plans,
  change_events, webhook_events, etc.

  Tables whose ownership is inherited through a parent (site_tokens, license_events,
  change_items) need predicates that join/validate the parent row, or preferably a
  tenant_id column with a composite FK for simpler enforcement.
*/
