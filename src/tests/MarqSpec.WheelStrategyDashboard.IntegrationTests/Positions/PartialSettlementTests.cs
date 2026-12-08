using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Positions;

// reference: REQUIREMENTS.md FR-8.5, FR-9;
// Partial settlement against a real, migrated Postgres: a leg settles the contracts it names, the rest stays open,
// and what is stored reads back the same in a new context.
[Collection(MigratedDatabaseGroup.Name)]
[Trait("Deployment", "None")]
public sealed class PartialSettlementTests(MigratedDatabaseFixture database)
{
    private static readonly DateTimeOffset Opened = new(2026, 3, 2, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly March20 = new(2026, 3, 20);
    private static readonly DateOnly April17 = new(2026, 4, 17);
    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 3, 10, 15, 0, 0, TimeSpan.Zero));

    private static WheelCycleService Service(WheelDbContext db) => new(db, new StubPrices(), Clock);

    private static LegInput Put(int contracts) => new(LegKind.SellCashSecuredPut, Opened, 0.65m, contracts, 110m, March20, 2.10m);

    private async Task<CycleView> OpenAsync(string ticker, int contracts)
    {
        await using var db = database.NewContext();
        return await Service(db).OpenAsync(new OpenCycleRequest(ticker, null, null, Put(contracts)), CancellationToken.None);
    }

    private async Task<CycleView> RecordAsync(long cycleId, LegInput leg)
    {
        await using var db = database.NewContext();
        return await Service(db).RecordLegAsync(cycleId, leg, CancellationToken.None);
    }

    private async Task<CycleView> ReadAsync(long cycleId)
    {
        await using var db = database.NewContext();
        return await Service(db).GetAsync(cycleId, CancellationToken.None);
    }

    // Hand-checked: 3 × 110 P at 2.10 less $0.65 is $629.35; 1 assigned is 100 shares for $11,000, so cost basis is
    // (11,000 − 629.35) ÷ 100 = 103.7065. A 115 C at 1.80 less $0.65 adds $179.35 (net $808.70, cost basis
    // 101.913), and called away at 115 the profit is 808.70 + 11,500 − 11,000 = $1,308.70.
    [Fact]
    public async Task Cycle_ShouldHoldSharesAndTheRestOfThePut_WhenOneOfThreePutsIsAssignedAndTheRestExpire()
    {
        var cycle = await OpenAsync("PART", contracts: 3);

        var assigned = await RecordAsync(cycle.Id, new LegInput(LegKind.Assignment, Opened.AddDays(18), 0m, Contracts: 1));
        assigned.State.Should().Be(CycleState.Open);
        assigned.SharesHeld.Should().Be(100);
        assigned.OpenOption.Should().Be(new OpenOptionView(OptionRight.Put, 110m, March20, 2, 2.10m, 10));
        assigned.CostBasis.Should().Be(103.7065m);
        assigned.Breakeven.Should().Be(103.7065m);

        await RecordAsync(cycle.Id, new LegInput(LegKind.Expire, Opened.AddDays(18), 0m));
        var holding = await RecordAsync(cycle.Id, new LegInput(LegKind.SellCoveredCall, Opened.AddDays(19), 0.65m, 1, 115m, April17, 1.80m));
        holding.CostBasis.Should().Be(101.913m);
        await RecordAsync(cycle.Id, new LegInput(LegKind.CalledAway, Opened.AddDays(46), 0m));

        var read = await ReadAsync(cycle.Id);
        read.State.Should().Be(CycleState.Closed);
        read.Legs.Select(l => (l.Kind, l.Contracts)).Should().Equal(
            (LegKind.SellCashSecuredPut, 3), (LegKind.Assignment, 1), (LegKind.Expire, 2), (LegKind.SellCoveredCall, 1), (LegKind.CalledAway, 1));
        read.Legs[2].ReplacesLegId.Should().Be(read.Legs[0].Id);
        read.Realized!.Profit.Should().Be(1_308.70m);
    }

    [Fact]
    public async Task RecordLeg_ShouldRefuseOnContractsAndStoreNothing_WhenAnAssignmentSettlesMoreThanAreOpen()
    {
        var cycle = await OpenAsync("OVER", contracts: 2);

        var act = () => RecordAsync(cycle.Id, new LegInput(LegKind.Assignment, Opened.AddDays(18), 0m, Contracts: 3));

        (await act.Should().ThrowAsync<PositionsException>()).Which.Errors["contracts"]
            .Should().Equal("Only 2 contract(s) are open; the leg cannot settle 3.");
        await using var db = database.NewContext();
        (await db.Legs.CountAsync(l => l.WheelCycleId == cycle.Id)).Should().Be(1);
    }

    // The expiry settled every contract left, so it follows the corrected put; the assignment named 1 and keeps it.
    [Fact]
    public async Task EditLeg_ShouldKeepAPartAssignmentsCountAndLetTheExpiryFollow_WhenThePutsContractsAreCorrected()
    {
        var cycle = await OpenAsync("PARTEDIT", contracts: 3);
        await RecordAsync(cycle.Id, new LegInput(LegKind.Assignment, Opened.AddDays(18), 0m, Contracts: 1));
        var expired = await RecordAsync(cycle.Id, new LegInput(LegKind.Expire, Opened.AddDays(18), 0m));

        await using (var db = database.NewContext())
        {
            await Service(db).EditLegAsync(cycle.Id, expired.Legs[0].Id, Put(4), CancellationToken.None);
        }

        var read = await ReadAsync(cycle.Id);
        read.Legs.Select(l => l.Contracts).Should().Equal(4, 1, 3);
        read.SharesHeld.Should().Be(100);
        read.OpenOption.Should().BeNull();
        await using var check = database.NewContext();
        (await check.LegRevisions.CountAsync(r => r.LegId == expired.Legs[2].Id && r.Change == LegChange.Adjusted)).Should().Be(1);
    }

    // The expiry took the 2 left after a buy-back; once the buy-back is void, it takes all 3.
    [Fact]
    public async Task VoidLeg_ShouldLetAnExpiryThatTookTheRestTakeEveryContract_WhenAPartBuyBackIsVoided()
    {
        var cycle = await OpenAsync("PARTVOID", contracts: 3);
        var bought = await RecordAsync(cycle.Id, new LegInput(LegKind.BuyToClose, Opened.AddDays(5), 0.65m, 1, BuyBackPerShare: 0.40m));
        bought.OpenOption!.Contracts.Should().Be(2);
        await RecordAsync(cycle.Id, new LegInput(LegKind.Expire, Opened.AddDays(18), 0m));

        await using (var db = database.NewContext())
        {
            await Service(db).VoidLegAsync(cycle.Id, bought.Legs[1].Id, null, CancellationToken.None);
        }

        var read = await ReadAsync(cycle.Id);
        read.State.Should().Be(CycleState.Closed);
        read.Legs.Where(l => l.VoidedAt is null).Select(l => l.Contracts).Should().Equal(3, 3);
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
