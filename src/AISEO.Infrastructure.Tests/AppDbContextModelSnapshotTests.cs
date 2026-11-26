using AISEO.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace AISEO.Infrastructure.Tests;

public sealed class AppDbContextModelSnapshotTests
{
    [Fact]
    public void SqlServerModelMatchesLatestMigrationSnapshot()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(
                "Server=localhost;Database=AISEO_ModelSnapshotValidation;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=False")
            .Options;

        using var db = new AppDbContext(options, new TenantContext());

        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot;
        Assert.NotNull(snapshot);

        // A ModelSnapshot exposes its model before provider-specific runtime
        // dependencies (including the relational model) have been initialized.
        // EF's migrator performs this initialization before comparing snapshots.
        var snapshotModel = db.GetService<IModelRuntimeInitializer>()
            .Initialize(snapshot!.Model, designTime: true)
            .GetRelationalModel();
        var currentModel = db.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var differences = db.GetService<IMigrationsModelDiffer>()
            .GetDifferences(snapshotModel, currentModel);

        var details = differences.Select(operation =>
        {
            var properties = operation.GetType()
                .GetProperties()
                .Where(property =>
                    property.CanRead &&
                    property.GetIndexParameters().Length == 0 &&
                    property.Name != "IsDestructiveChange")
                .Select(property => $"{property.Name}={property.GetValue(operation)}");

            return $"{operation.GetType().Name}: {string.Join(", ", properties)}";
        });

        Assert.True(
            differences.Count == 0,
            "The current AppDbContext model differs from AppDbContextModelSnapshot:"
            + Environment.NewLine
            + string.Join(Environment.NewLine, details));
    }
}
