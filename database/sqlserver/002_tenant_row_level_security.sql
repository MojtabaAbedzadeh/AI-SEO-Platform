/*
  SQL Server Row-Level Security bootstrap for AI SEO Platform.

  Prerequisites:
  - EF Core has created dbo.sites and dbo.licenses.
  - Execute as a database administrator during deployment.
  - The runtime application principal must NOT be sysadmin or db_owner.
  - The runtime principal must not have permission to alter/drop this policy
    or alter the predicate function.

  This script is safe to re-run: it creates the policy only when absent and
  never drops/recreates an existing policy during normal deployment.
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
    WHERE @tenant_id =
        TRY_CONVERT(uniqueidentifier, SESSION_CONTEXT(N'tenant_id'))
);
GO

IF NOT EXISTS
(
    SELECT 1
    FROM sys.security_policies
    WHERE name = N'TenantIsolationPolicy'
      AND schema_id = SCHEMA_ID(N'security')
)
BEGIN
    EXEC(N'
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
    ');
END;
GO

-- Re-enable an existing policy if an operator disabled it intentionally
-- during maintenance. This does not replace or drop its predicates.
IF EXISTS
(
    SELECT 1
    FROM sys.security_policies
    WHERE name = N'TenantIsolationPolicy'
      AND schema_id = SCHEMA_ID(N'security')
      AND is_enabled = 0
)
BEGIN
    ALTER SECURITY POLICY security.TenantIsolationPolicy
    WITH (STATE = ON);
END;
GO

/*
  Coverage boundary:
  - This initial policy protects sites and licenses only.
  - tenants and tenant_user are control-plane tables used to resolve and
    validate membership before tenant SESSION_CONTEXT is established.
  - Do not expose unrestricted access to those tables from customer APIs.
  - Every new tenant-owned table must receive FILTER and BLOCK predicates.
  - Prefer tenant_id on tenant-owned tables and composite foreign keys for
    child records so ownership is enforceable without joining parent tables.

  Do not treat SESSION_CONTEXT as an authentication mechanism. The API must
  validate the user's active membership before setting it. RLS is a database
  defense-in-depth boundary against accidental cross-tenant queries.
*/
