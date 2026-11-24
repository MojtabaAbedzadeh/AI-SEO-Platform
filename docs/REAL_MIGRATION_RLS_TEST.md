# Real SQL Server migration/RLS integration test

`RealMigrationRlsTests` creates a disposable database and invokes the same EF Core `Database.MigrateAsync()` pipeline used by the application. It does not create the RLS function or policy itself.

The test verifies:
- All migrations apply to a clean SQL Server database.
- `TenantIsolationPolicy` exists and is enabled.
- The policy has 15 predicates across `sites`, `licenses`, and `crawl_queue`.
- Two tenants can write their own rows and each tenant sees only its own rows.
- Cross-tenant queue insertion and site ownership reassignment are rejected.
- Missing tenant context exposes no tenant-owned rows.
- A pooled SqlClient connection does not leak the previous logical borrower's session context.

Run against a disposable SQL Server instance:

```powershell
$env:AISEO_TEST_SQLSERVER = "Server=localhost,14333;User ID=sa;Password=<your-test-password>;Encrypt=True;TrustServerCertificate=True;"
dotnet test src/AISEO.SqlServer.IntegrationTests/AISEO.SqlServer.IntegrationTests.csproj --configuration Release
```

The test creates and drops a uniquely named database. Use a dedicated disposable SQL Server instance and an account with permission to create/drop databases. Never point this test at a production server.
