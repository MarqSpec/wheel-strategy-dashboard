using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Positions;

// reference: REQUIREMENTS.md FR-8.6;
// An assignment filled before its option's expiry is accepted, stored like any other, and read back marked early.
[Collection(MigratedDatabaseGroup.Name)]
[Trait("Deployment", "None")]
public sealed class EarlyAssignmentTests(MigratedDatabaseFixture database)
{
    private static readonly DateTimeOffset Opened = new(2026, 3, 2, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly March20 = new(2026, 3, 20);
    private static readonly DateOnly April17 = new(2026, 4, 17);
    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 3, 10, 15, 0, 0, TimeSpan.Zero));

    private static WheelCycleService Service(WheelDbContext db) => new(db, new StubPrices(), Clock);

    private async Task<CycleView> RecordAsync(long cycleId, LegInput leg)
    {
        await using var db = database.NewContext();
        return await Service(db).RecordLegAsync(cycleId, leg, CancellationToken.None);
    }

    // Hand-checked: 110 P at 2.10 less $0.65 is $209.35, so cost basis is 110 − 2.0935 = 107.9065 whatever the date.
    [Fact]
    public async Task RecordLeg_ShouldAcceptAndMarkEarly_WhenThePutIsAssignedBeforeExpiry()
    {
        CycleView cycle;
        await using (var db = database.NewContext())
        {
            cycle = await Service(db).OpenAsync(
                new OpenCycleRequest("EARLY", null, null, new LegInput(LegKind.SellCashSecuredPut, Opened, 0.65m, 1, 110m, March20, 2.10m)),
                CancellationToken.None);
        }

        var assigned = await RecordAsync(cycle.Id, new LegInput(LegKind.Assignment, Opened.AddDays(5), 0m));
        await RecordAsync(cycle.Id, new LegInput(LegKind.SellCoveredCall, Opened.AddDays(6), 0.65m, 1, 115m, April17, 1.80m));

        await using var read = database.NewContext();
        var view = await Service(read).GetAsync(cycle.Id, CancellationToken.None);
        assigned.CostBasis.Should().Be(107.9065m);
        view.Legs.Select(l => (l.Kind, l.Early)).Should().Equal(
            (LegKind.SellCashSecuredPut, false), (LegKind.Assignment, true), (LegKind.SellCoveredCall, false));
    }

    private sealed class StubPrices : ICyclePrices
    {
        public Task<CyclePrices> GetAsync(CyclePriceRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(CyclePrices.None);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
