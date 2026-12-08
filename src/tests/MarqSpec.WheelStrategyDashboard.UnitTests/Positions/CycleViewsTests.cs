using FluentAssertions;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Positions;

public sealed class CycleViewsTests
{
    private static readonly DateTimeOffset Opened = new(2026, 3, 2, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly March20 = new(2026, 3, 20);
    private static readonly DateOnly AsOf = new(2026, 3, 10);
    private static readonly SavedRuleSet Rules = new() { Id = 7, Name = "Default", Rules = RuleSet.Default };

    private static Leg Put(long id = 1, int contracts = 1) => new()
    {
        Id = id,
        Kind = LegKind.SellCashSecuredPut,
        Underlying = "SYN",
        Strike = 110m,
        Expiry = March20,
        Right = OptionRight.Put,
        Contracts = contracts,
        PremiumPerShare = 2.00m,
        Fees = 0m,
        FilledAt = Opened,
    };

    private static WheelCycle Cycle(params Leg[] legs) =>
        new() { Id = 3, Underlying = "SYN", OpenedAt = Opened, SavedRuleSet = Rules, Legs = [.. legs] };

    private static PricePoint Price(decimal value) => new(value, DataFreshness.Simulated, Opened.AddDays(8));

    [Fact]
    public void Build_ShouldShowEachCutoffAgainstItsPrice_WhenAnOptionIsOpen()
    {
        var view = CycleViews.Build(Cycle(Put()), new CyclePrices(Price(109m), Price(0.90m), Price(113.5m)), AsOf);

        view.State.Should().Be(CycleState.Open);
        view.OpenOption!.DaysToExpiry.Should().Be(10);
        view.Cutoffs.Should().BeEquivalentTo(
        [
            new CutoffView(CutoffKind.ProfitTake, true, 1.00m, 0.90m, true, null),
            new CutoffView(CutoffKind.RollAtDaysToExpiry, true, 21m, 10m, true, new DateOnly(2026, 2, 27)),
            new CutoffView(CutoffKind.StrikeTested, true, 110m, 109m, true, null),
            new CutoffView(CutoffKind.StopLoss, true, 6.00m, 0.90m, false, null),
        ]);
        view.Breakeven.Should().Be(108m);
        view.PutStrike.Should().Be(110m);
        view.Prices.Entry!.Value.Should().Be(113.5m);
    }

    [Fact]
    public void Build_ShouldLeaveTheHitUnknown_WhenThePricesCouldNotBeRead()
    {
        var view = CycleViews.Build(Cycle(Put()), CyclePrices.None, AsOf);

        view.Cutoffs.Single(c => c.Kind == CutoffKind.ProfitTake).Hit.Should().BeNull();
        view.Cutoffs.Single(c => c.Kind == CutoffKind.StrikeTested).Current.Should().BeNull();
    }

    [Fact]
    public void Build_ShouldTakeTheEntryPriceFromTheScan_WhenACandidateIsLinked()
    {
        var cycle = Cycle(Put());
        cycle.ScanCandidate = new ScanCandidate
        {
            Id = 40,
            Underlying = "SYN",
            UnderlyingPrice = 112.25m,
            Freshness = DataFreshness.Delayed,
            QuotedAt = Opened.AddHours(-1),
        };

        var view = CycleViews.Build(cycle, new CyclePrices(Price(109m), null, Price(999m)), AsOf);

        view.ScanCandidate!.Id.Should().Be(40);
        view.Prices.Entry.Should().Be(new PricePoint(112.25m, DataFreshness.Delayed, Opened.AddHours(-1)));
    }

    [Fact]
    public void Build_ShouldReportTheRealizedReturnAndPointEachLegAtTheOneItSettles_WhenTheCycleIsClosed()
    {
        var expire = new Leg
        {
            Id = 2,
            Kind = LegKind.Expire,
            Underlying = "SYN",
            Strike = 110m,
            Expiry = March20,
            Right = OptionRight.Put,
            Contracts = 1,
            FilledAt = new DateTimeOffset(2026, 3, 20, 21, 0, 0, TimeSpan.Zero),
        };
        var cycle = Cycle(expire, Put());

        var view = CycleViews.Build(cycle, new CyclePrices(Price(1m), Price(1m), Price(1m)), AsOf);

        view.State.Should().Be(CycleState.Closed);
        view.Legs.Select(l => l.Id).Should().Equal(1, 2);
        view.Legs[1].ReplacesLegId.Should().Be(1);
        view.Cutoffs.Should().BeEmpty();
        view.Prices.Should().Be(CyclePrices.None);
        view.Realized.Should().Be(new RealizedView(200m, 11_000m, 200m / 11_000m, 200m / 11_000m * 365m / 18m, 18, LegKind.Expire));
    }

    [Fact]
    public void Build_ShouldListAVoidLegFlaggedAndLeaveItOutOfTheCycle_WhenALegIsVoid()
    {
        var wrong = new Leg
        {
            Id = 2,
            Kind = LegKind.Expire,
            Underlying = "SYN",
            Strike = 110m,
            Expiry = March20,
            Right = OptionRight.Put,
            Contracts = 1,
            FilledAt = Opened.AddDays(1),
            VoidedAt = Opened.AddDays(2),
            VoidReason = "Entered on the wrong cycle",
        };

        var view = CycleViews.Build(Cycle(Put(), wrong), CyclePrices.None, AsOf);

        view.State.Should().Be(CycleState.Open);
        view.OpenOption.Should().NotBeNull();
        view.NetPremium.Should().Be(200m);
        view.Legs.Should().HaveCount(2);
        view.Legs[1].VoidedAt.Should().Be(Opened.AddDays(2));
        view.Legs[1].VoidReason.Should().Be("Entered on the wrong cycle");
        view.Legs[1].Net.Should().Be(0m);
        view.Legs[0].VoidedAt.Should().BeNull();
    }

    [Fact]
    public void Build_ShouldShowAVoidCycleWithNoPricesCutoffsOrOutcome_WhenTheCycleIsVoid()
    {
        var cycle = Cycle(Put());
        cycle.VoidedAt = Opened.AddDays(3);
        cycle.VoidReason = "Never traded";

        var view = CycleViews.Build(cycle, new CyclePrices(Price(109m), Price(0.90m), null), AsOf);

        view.State.Should().Be(CycleState.Void);
        view.VoidedAt.Should().Be(Opened.AddDays(3));
        view.VoidReason.Should().Be("Never traded");
        view.Cutoffs.Should().BeEmpty();
        view.Prices.Should().Be(CyclePrices.None);
        view.Realized.Should().BeNull();
    }

    // a settling leg that took every open contract keeps following the option; one that took part keeps its count.
    [Fact]
    public void ToInputs_ShouldSettleEveryOpenContract_WhenTheStoredLegSettledAllThatWasOpen()
    {
        var legs = new List<Leg>
        {
            Put(1, contracts: 3),
            Settle(2, LegKind.Assignment, contracts: 1),
            Settle(3, LegKind.Expire, contracts: 2),
        };

        var inputs = CycleViews.ToInputs(legs);

        inputs.Select(i => i.Contracts).Should().Equal(3, 1, null);
    }

    [Fact]
    public void ToInputs_ShouldKeepEveryContractCount_WhenNoSettlingLegFollows()
    {
        var inputs = CycleViews.ToInputs([Put(1, contracts: 2), Settle(2, LegKind.Assignment, contracts: 2)]);

        inputs.Select(i => i.Contracts).Should().Equal(2, null);
    }

    [Fact]
    public void Build_ShouldNetOnlyTheSettledContracts_WhenOneOfThreePutsIsAssigned()
    {
        var view = CycleViews.Build(
            Cycle(Put(1, contracts: 3), Settle(2, LegKind.Assignment, contracts: 1)), CyclePrices.None, AsOf);

        view.SharesHeld.Should().Be(100);
        view.OpenOption.Should().BeEquivalentTo(new { Right = OptionRight.Put, Strike = 110m, Contracts = 2 });
        view.Legs[1].Contracts.Should().Be(1);
        view.Legs[1].Net.Should().Be(-11_000m);
        view.Legs[1].ReplacesLegId.Should().Be(1);
    }

    private static Leg Settle(long id, LegKind kind, int contracts) => new()
    {
        Id = id,
        Kind = kind,
        Underlying = "SYN",
        Strike = 110m,
        Expiry = March20,
        Right = OptionRight.Put,
        Contracts = contracts,
        Fees = 0m,
        FilledAt = Opened.AddDays(id),
        ReplacesLegId = 1,
    };

    // early is the New York fill date before the settled option's expiry; 03:00 UTC on the 20th is the 19th there.
    [Theory]
    [InlineData(LegKind.Assignment, "2026-03-20T03:00:00Z", true)]
    [InlineData(LegKind.Assignment, "2026-03-20T15:00:00Z", false)]
    [InlineData(LegKind.Assignment, "2026-03-23T15:00:00Z", false)]
    [InlineData(LegKind.CalledAway, "2026-03-19T15:00:00Z", true)]
    [InlineData(LegKind.Expire, "2026-03-10T15:00:00Z", false)]
    [InlineData(LegKind.BuyToClose, "2026-03-10T15:00:00Z", false)]
    public void IsEarly_ShouldMarkOnlyASettlementBeforeExpiry_WhenReadInNewYorkTime(LegKind kind, string filledAt, bool expected)
    {
        CycleViews.IsEarly(kind, DateTimeOffset.Parse(filledAt, System.Globalization.CultureInfo.InvariantCulture), March20)
            .Should().Be(expected);
    }

    // Hand-checked: 110 P at 2.00 with no fees, assigned, is a cost basis of 108 on any date.
    [Theory]
    [InlineData(5, true)]
    [InlineData(18, false)]
    public void Build_ShouldMarkTheAssignmentByItsDateAndLeaveCostBasisAlone_WhenThePutIsAssigned(int day, bool early)
    {
        var view = CycleViews.Build(Cycle(Put(), Assigned(day)), CyclePrices.None, AsOf);

        view.Legs[1].Early.Should().Be(early);
        view.CostBasis.Should().Be(108m);
        view.Breakeven.Should().Be(108m);
    }

    [Fact]
    public void Build_ShouldMarkAVoidEarlyAssignment_WhenItIsShownAsStored()
    {
        var voided = Assigned(5);
        voided.VoidedAt = Opened.AddDays(6);

        CycleViews.Build(Cycle(Put(), voided), CyclePrices.None, AsOf).Legs[1].Early.Should().BeTrue();
    }

    private static Leg Assigned(int day) => new()
    {
        Id = 2,
        Kind = LegKind.Assignment,
        Underlying = "SYN",
        Strike = 110m,
        Expiry = March20,
        Right = OptionRight.Put,
        Contracts = 1,
        FilledAt = Opened.AddDays(day),
        ReplacesLegId = 1,
    };
}
