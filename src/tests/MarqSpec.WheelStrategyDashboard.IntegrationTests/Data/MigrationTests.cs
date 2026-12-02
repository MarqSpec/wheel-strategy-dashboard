using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;

[Collection(MigratedDatabaseGroup.Name)]
[Trait("Deployment", "None")]
public sealed class MigrationTests(MigratedDatabaseFixture database)
{
    [Fact]
    public async Task Migrate_ShouldCreateEveryTable_WhenAppliedToAnEmptyDatabase()
    {
        await using var context = database.NewContext();

        var tables = await context.Database
            .SqlQueryRaw<string>("SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public'")
            .ToListAsync();

        tables.Should().Contain(["SavedRuleSet", "ScanRun", "ScanCandidate", "WheelCycle", "Leg", "BacktestRun", "BacktestCycle"]);
    }

    [Fact]
    public async Task Migrate_ShouldLeaveNoMigrationPending_WhenApplied()
    {
        await using var context = database.NewContext();

        (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        (await context.Database.GetAppliedMigrationsAsync()).Should().NotBeEmpty();
    }
}
