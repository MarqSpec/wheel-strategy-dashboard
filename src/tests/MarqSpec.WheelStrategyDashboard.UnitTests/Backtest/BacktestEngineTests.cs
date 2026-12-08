using FluentAssertions;
using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Backtest;

// reference: REQUIREMENTS.md FR-14, NFR-5, D-12;
public sealed class BacktestEngineTests
{
    private const string Ticker = "SYN";
    private static readonly FillModel Fill = new(SpreadFraction: 0.25m, CommissionPerContract: 0.65m);

    // Two cycles, every figure worked by hand. The data spread is 5% of mid and the fill takes 25% of it, so a sale
    // fills at mid − 1.25% of mid and a buy-back at mid + 1.25% of mid; each trade pays 0.65.
    //   Jan 2  sell the 95 put (Feb 7) at 2.00 mid: 1.975 a share, credit 197.50 − 0.65 = 196.85. The 0.40-delta
    //          put beside it fails the delta rule.
    //   Jan 3  it is at 0.95 mid: buy-back 0.961875 ≤ the profit-take's 0.9875, so it is bought back for
    //          96.1875 + 0.65 = 96.8375. Cycle 1 made 100.0125 on 9,500 collateral.
    //   Jan 6  sell the 100 put (Feb 7) at 3.00 mid: 2.9625, credit 295.60.
    //   Feb 7  expiry, the shares close at 97: assigned, 100 shares for 10,000.
    //   Feb 10 sell the 102 call (Mar 14) at 1.50 mid: 1.48125, credit 147.475.
    //   Feb 21 the 0.50 dividend that went ex on Feb 20 is credited: 50.
    //   Mar 14 expiry, the shares close at 105: called away at 102, 10,200.
    //   Cycle 2 made 295.60 + 147.475 + 50 + 200 = 693.075 on 10,000.
    private static readonly DateOnly Jan2 = new(2025, 1, 2);
    private static readonly DateOnly Jan3 = new(2025, 1, 3);
    private static readonly DateOnly Jan6 = new(2025, 1, 6);
    private static readonly DateOnly Feb7 = new(2025, 2, 7);
    private static readonly DateOnly Feb10 = new(2025, 2, 10);
    private static readonly DateOnly Feb21 = new(2025, 2, 21);
    private static readonly DateOnly Mar14 = new(2025, 3, 14);

    [Fact]
    public void Run_ShouldMatchTheHandCheckedTwoCycleScenario()
    {
        var result = BacktestEngine.Run(Inputs(20_000m), TwoCycles());

        result.Cycles.Should().HaveCount(2);
        var first = result.Cycles[0];
        first.OpenedOn.Should().Be(Jan2);
        first.ClosedOn.Should().Be(Jan3);
        first.Collateral.Should().Be(9_500m);
        first.NetPremium.Should().Be(100.0125m);
        first.RealizedPnl.Should().Be(100.0125m);
        first.RealizedReturn.Should().Be(Math.Round(100.0125m / 9_500m, BacktestEngine.RatioDecimals), "returns are rounded to the places they are stored at");
        first.Legs.Select(l => (l.Date, l.Kind, l.Strike, l.PricePerShare, l.Fees, l.Reason)).Should().Equal(
            (Jan2, LegKind.SellCashSecuredPut, 95m, 1.975m, 0.65m, (CutoffKind?)null),
            (Jan3, LegKind.BuyToClose, 95m, 0.961875m, 0.65m, CutoffKind.ProfitTake));

        var second = result.Cycles[1];
        second.OpenedOn.Should().Be(Jan6);
        second.ClosedOn.Should().Be(Mar14);
        second.Collateral.Should().Be(10_000m);
        second.NetPremium.Should().Be(443.075m);
        second.Dividends.Should().Be(50m);
        second.RealizedPnl.Should().Be(693.075m);
        second.RealizedReturn.Should().Be(0.069308m, "693.075 / 10,000 = 0.0693075, rounded to the 6 places it is stored at");
        second.Legs.Select(l => (l.Date, l.Kind, l.Right, l.Strike, l.PricePerShare)).Should().Equal(
            (Jan6, LegKind.SellCashSecuredPut, OptionRight.Put, 100m, 2.9625m),
            (Feb7, LegKind.Assignment, OptionRight.Put, 100m, 0m),
            (Feb10, LegKind.SellCoveredCall, OptionRight.Call, 102m, 1.48125m),
            (Mar14, LegKind.CalledAway, OptionRight.Call, 102m, 0m));

        result.EndingEquity.Should().Be(20_793.0875m);
        result.TotalReturn.Should().Be(Math.Round(793.0875m / 20_000m, BacktestEngine.RatioDecimals));
        result.AnnualizedReturn.Should().BeApproximately(
            (decimal)(Math.Pow(1 + (double)(793.0875m / 20_000m), 365d / 71d) - 1), 0.000001m);
        result.MaxDrawdown.Should().Be(Math.Round(4.4m / 20_100.0125m, BacktestEngine.RatioDecimals));
        result.AssignmentCount.Should().Be(1);
        result.CalledAwayCount.Should().Be(1);
        result.ClosedCycleCount.Should().Be(2);
        result.TradingDays.Should().Be(7);
        result.DataFrom.Should().Be(Jan2);
        result.DataTo.Should().Be(Mar14);
        result.Equity.Select(p => (p.Date, p.Equity)).Should().Equal(
            (Jan2, 19_996.85m),
            (Jan3, 20_100.0125m),
            (Jan6, 20_095.6125m),
            (Feb7, 20_095.6125m),
            (Feb10, 20_293.0875m),
            (Feb21, 20_543.0875m),
            (Mar14, 20_793.0875m));
    }

    [Fact]
    public void Run_ShouldGiveTheSameResult_ForTheSameInputsInAnyOrder()
    {
        var market = TwoCycles();
        var shuffled = new BacktestMarket(
            [.. market.Underlying.Reverse()], [.. market.Options.Reverse()], [.. market.Dividends.Reverse()]);

        var first = BacktestEngine.Run(Inputs(20_000m), market);
        var again = BacktestEngine.Run(Inputs(20_000m), market);
        var reordered = BacktestEngine.Run(Inputs(20_000m), shuffled);

        again.Should().BeEquivalentTo(first, o => o.WithStrictOrdering());
        reordered.Should().BeEquivalentTo(first, o => o.WithStrictOrdering());
    }

    [Fact]
    public void Run_ShouldStateEveryAssumption_EarlyAssignmentAmongThem()
    {
        var result = BacktestEngine.Run(Inputs(20_000m), TwoCycles());

        result.Assumptions.Should().Contain(a => a.Contains("early assignment is not modelled", StringComparison.Ordinal));
        result.Assumptions.Should().Contain(a => a.Contains("25% of the spread", StringComparison.Ordinal)
            && a.Contains("0.65", StringComparison.Ordinal));
        result.Assumptions.Should().Contain(a => a.Contains("open interest", StringComparison.Ordinal));
        result.Assumptions.Should().Contain(a => a.Contains("the cash its puts do not secure", StringComparison.Ordinal));
    }

    [Fact]
    public void Run_ShouldSellNothing_WhenTheCollateralDoesNotFitTheCash()
    {
        var result = BacktestEngine.Run(Inputs(9_499m), TwoCycles());

        result.Cycles.Should().BeEmpty();
        result.EndingEquity.Should().Be(9_499m);
        result.TotalReturn.Should().Be(0m);
    }

    [Fact]
    public void Run_ShouldSellNothing_WhenTheDataSpreadIsWiderThanTheRuleAllows()
    {
        var result = BacktestEngine.Run(Inputs(20_000m) with { SpreadPercent = 11m }, TwoCycles());

        result.Cycles.Should().BeEmpty();
    }

    [Fact]
    public void Run_ShouldBuyBackAndCloseTheCycle_WhenTheStopFires()
    {
        var market = new BacktestMarket(
            [Day(Jan2, 100m), Day(Jan3, 90m)],
            [Put(Jan2, 95m, Feb7, 2.00m, -0.25m), Put(Jan3, 95m, Feb7, 6.00m, -0.60m)],
            []);

        var result = BacktestEngine.Run(Inputs(20_000m), market);

        // The stop fires above 1.975 × 3 = 5.925; the buy-back is 6.075. The strike is tested too, but the stop wins.
        var cycle = result.Cycles.Should().ContainSingle().Subject;
        cycle.ClosedOn.Should().Be(Jan3);
        cycle.Legs[^1].Should().Match<SimulatedLeg>(l => l.Kind == LegKind.BuyToClose && l.Reason == CutoffKind.StopLoss
            && l.PricePerShare == 6.075m);
        cycle.RealizedPnl.Should().Be(196.85m - 607.5m - 0.65m);
        // The peak is the starting cash, not the first close (19,996.85): the drawdown is measured from 20,000.
        result.Equity[^1].Equity.Should().Be(19_588.70m);
        result.MaxDrawdown.Should().Be(Math.Round(411.30m / 20_000m, BacktestEngine.RatioDecimals));
    }

    [Fact]
    public void Run_ShouldRollToAnotherPut_WhenTheStrikeIsTested()
    {
        var market = new BacktestMarket(
            [Day(Jan2, 100m), Day(Jan3, 95m)],
            [
                Put(Jan2, 95m, Feb7, 2.00m, -0.25m),
                Put(Jan3, 95m, Feb7, 3.00m, -0.45m),
                Put(Jan3, 90m, new DateOnly(2025, 2, 14), 2.40m, -0.27m),
            ],
            []);

        var result = BacktestEngine.Run(Inputs(20_000m), market);

        var cycle = result.Cycles.Should().ContainSingle().Subject;
        cycle.ClosedOn.Should().BeNull();
        cycle.RealizedPnl.Should().BeNull();
        cycle.RealizedReturn.Should().BeNull();
        var roll = cycle.Legs[^1];
        roll.Kind.Should().Be(LegKind.Roll);
        roll.Reason.Should().Be(CutoffKind.StrikeTested);
        roll.Strike.Should().Be(90m);
        roll.Expiry.Should().Be(new DateOnly(2025, 2, 14));
        roll.PricePerShare.Should().Be(2.37m);
        roll.BuyBackPerShare.Should().Be(3.0375m);
        roll.RolledFromStrike.Should().Be(95m);
        roll.RolledFromExpiry.Should().Be(Feb7);
        roll.Fees.Should().Be(1.30m);
        cycle.NetPremium.Should().Be(196.85m + 237m - 303.75m - 1.30m);
        cycle.Collateral.Should().Be(9_500m, "a cycle's collateral is the most its puts secured at once");
    }

    [Fact]
    public void Run_ShouldBuyBackAndClose_WhenARollFindsNoOptionThatMeetsTheRules()
    {
        var rules = RuleSet.Default with { Cutoffs = RuleSet.Default.Cutoffs with { RollAtDaysToExpiry = 35 } };
        var market = new BacktestMarket(
            [Day(Jan2, 100m), Day(Jan3, 100m)],
            [Put(Jan2, 95m, Feb7, 2.00m, -0.25m), Put(Jan3, 95m, Feb7, 1.80m, -0.24m)],
            []);

        var result = BacktestEngine.Run(Inputs(20_000m) with { Rules = rules }, market);

        var cycle = result.Cycles.Should().ContainSingle().Subject;
        cycle.ClosedOn.Should().Be(Jan3);
        cycle.Legs[^1].Should().Match<SimulatedLeg>(l => l.Kind == LegKind.BuyToClose && l.Reason == CutoffKind.RollAtDaysToExpiry);
    }

    [Fact]
    public void Run_ShouldLetThePutExpire_WhenItIsOutOfTheMoneyAtExpiry()
    {
        var market = new BacktestMarket(
            [Day(Jan2, 100m), Day(Feb7, 95m)],
            [Put(Jan2, 95m, Feb7, 2.00m, -0.25m)],
            []);

        var result = BacktestEngine.Run(Inputs(20_000m), market);

        // Exactly at the strike is not in the money, so it is not assigned.
        var cycle = result.Cycles.Should().ContainSingle().Subject;
        cycle.Legs[^1].Kind.Should().Be(LegKind.Expire);
        cycle.ClosedOn.Should().Be(Feb7);
        cycle.RealizedPnl.Should().Be(196.85m);
        result.AssignmentCount.Should().Be(0);
        result.EndingEquity.Should().Be(20_196.85m);
    }

    [Fact]
    public void Run_ShouldKeepTheShares_WhenACoveredCallIsStopped()
    {
        var market = new BacktestMarket(
            [Day(Jan2, 100m), Day(Feb7, 97m), Day(Feb10, 99m), Day(Feb21, 110m)],
            [
                Put(Jan2, 100m, Feb7, 3.00m, -0.28m),
                Call(Feb10, 102m, Mar14, 1.50m, 0.25m),
                Call(Feb21, 102m, Mar14, 9.00m, 0.85m),
            ],
            []);

        var result = BacktestEngine.Run(Inputs(20_000m), market);

        var cycle = result.Cycles.Should().ContainSingle().Subject;
        cycle.ClosedOn.Should().BeNull();
        cycle.Legs.Select(l => l.Kind).Should().Equal(
            LegKind.SellCashSecuredPut, LegKind.Assignment, LegKind.SellCoveredCall, LegKind.BuyToClose);
        cycle.Legs[^1].Reason.Should().Be(CutoffKind.StopLoss);
        result.Equity[^1].Equity.Should().Be(20_000m + 295.60m + 147.475m - 911.25m - 0.65m + 1_000m);
    }

    [Fact]
    public void Run_ShouldRefuseInputsThatAreNotValid()
    {
        var act = () => BacktestEngine.Run(Inputs(20_000m) with { Fill = new FillModel(0.75m, -1m) }, TwoCycles());

        act.Should().Throw<ArgumentException>().WithMessage("*spread fraction*");
    }

    [Theory]
    [InlineData(-0.01, 0.65, "The spread fraction must be from 0 to 0.5.")]
    [InlineData(0.51, 0.65, "The spread fraction must be from 0 to 0.5.")]
    [InlineData(0.25, -0.01, "The commission per contract cannot be negative.")]
    public void FillModel_ShouldNameWhatIsWrong(double fraction, double commission, string error)
    {
        new FillModel((decimal)fraction, (decimal)commission).Errors().Should().Equal(error);
    }

    [Fact]
    public void FillModel_ShouldSellBelowMidAndBuyAboveIt_ByTheFractionOfTheSpread()
    {
        Fill.SellPrice(mid: 2.00m, spread: 0.10m).Should().Be(1.975m);
        Fill.BuyPrice(mid: 2.00m, spread: 0.10m).Should().Be(2.025m);
        Fill.SellPrice(mid: 0.01m, spread: 0.10m).Should().Be(0m);
    }

    [Fact]
    public void FillModel_ShouldDefaultToD12_ATwentyFivePercentSpreadFractionAndNoCommission()
    {
        FillModel.Default.Should().Be(new FillModel(SpreadFraction: 0.25m, CommissionPerContract: 0m));
        new FillModel().Should().Be(FillModel.Default);
    }

    [Fact]
    public void Run_ShouldRoundRatiosHalfToEven()
    {
        // A commission of 0.875 makes the credit 197.50 − 0.875 = 196.625, so the cycle's return is 196.625 / 10,000 =
        // 0.0196625: half to even keeps 0.019662, where half away from zero would give 0.019663.
        var market = new BacktestMarket(
            [Day(Jan2, 102m), Day(Feb7, 101m)],
            [Put(Jan2, 100m, Feb7, 2.00m, -0.25m)],
            []);

        var result = BacktestEngine.Run(Inputs(20_000m) with { Fill = Fill with { CommissionPerContract = 0.875m } }, market);

        var cycle = result.Cycles.Should().ContainSingle().Subject;
        cycle.RealizedPnl.Should().Be(196.625m);
        cycle.RealizedReturn.Should().Be(0.019662m);
    }

    [Fact]
    public void Run_ShouldSellTheOptionWithTheHighestAnnualizedReturn_ThenTheNearerExpiry_ThenTheLowerStrike()
    {
        var feb16 = new DateOnly(2025, 2, 16);
        var highest = new BacktestMarket(
            [Day(Jan2, 100m)],
            [Put(Jan2, 90m, Feb7, 1.00m, -0.22m), Put(Jan2, 95m, Feb7, 2.00m, -0.25m), Put(Jan2, 92m, Feb7, 1.20m, -0.23m)],
            []);
        var tied = new BacktestMarket(
            [Day(Jan2, 100m)],
            [
                Put(Jan2, 80m, feb16, 2.00m, -0.26m),
                Put(Jan2, 100m, Feb7, 2.00m, -0.29m),
                Put(Jan2, 50m, Feb7, 1.00m, -0.21m),
            ],
            []);

        BacktestEngine.Run(Inputs(20_000m), highest).Cycles.Single().Legs[0].Strike.Should().Be(95m);
        // 2.00 on 100 and 1.00 on 50 over 36 days, and 2.00 on 80 over 45, all annualize to 73/360: the Feb 7 expiry is
        // nearer, and of its two the 50 strike is lower.
        BacktestEngine.Run(Inputs(20_000m), tied).Cycles.Single().Legs[0].Strike.Should().Be(50m);
    }

    [Fact]
    public void Run_ShouldTakeTheProfit_WhenTheRollAtNDaysToExpiryFiresTheSameSession()
    {
        var rules = RuleSet.Default with { Cutoffs = RuleSet.Default.Cutoffs with { RollAtDaysToExpiry = 35 } };
        var market = new BacktestMarket(
            [Day(Jan2, 100m), Day(Jan3, 103m)],
            [
                Put(Jan2, 95m, Feb7, 2.00m, -0.25m),
                Put(Jan3, 95m, Feb7, 0.90m, -0.14m),
                Put(Jan3, 97m, new DateOnly(2025, 2, 14), 2.40m, -0.25m),
            ],
            []);

        var result = BacktestEngine.Run(Inputs(20_000m) with { Rules = rules }, market);

        // 35 days to expiry fires the roll, and the 0.91125 buy-back is under the 0.9875 profit-take: the profit wins.
        result.Cycles[0].Legs[^1].Should().Match<SimulatedLeg>(l => l.Kind == LegKind.BuyToClose && l.Reason == CutoffKind.ProfitTake);
    }

    [Fact]
    public void Run_ShouldRollForTheTestedStrike_WhenTheRollAtNDaysToExpiryFiresTheSameSession()
    {
        var rules = RuleSet.Default with { Cutoffs = RuleSet.Default.Cutoffs with { RollAtDaysToExpiry = 35 } };
        var market = new BacktestMarket(
            [Day(Jan2, 100m), Day(Jan3, 95m)],
            [
                Put(Jan2, 95m, Feb7, 2.00m, -0.25m),
                Put(Jan3, 95m, Feb7, 3.00m, -0.45m),
                Put(Jan3, 90m, new DateOnly(2025, 2, 14), 2.40m, -0.27m),
            ],
            []);

        var result = BacktestEngine.Run(Inputs(20_000m) with { Rules = rules }, market);

        result.Cycles[0].Legs[^1].Should().Match<SimulatedLeg>(l => l.Kind == LegKind.Roll && l.Reason == CutoffKind.StrikeTested);
    }

    [Fact]
    public void Run_ShouldRaiseTheCyclesCollateral_WhenItRollsToAHigherStrike()
    {
        var rules = RuleSet.Default with { Cutoffs = RuleSet.Default.Cutoffs with { RollAtDaysToExpiry = 35 } };
        var market = new BacktestMarket(
            [Day(Jan2, 100m), Day(Jan3, 103m)],
            [
                Put(Jan2, 95m, Feb7, 2.00m, -0.25m),
                Put(Jan3, 95m, Feb7, 1.80m, -0.22m),
                Put(Jan3, 98m, new DateOnly(2025, 2, 14), 2.40m, -0.25m),
            ],
            []);

        var result = BacktestEngine.Run(Inputs(20_000m) with { Rules = rules }, market);

        var cycle = result.Cycles.Should().ContainSingle().Subject;
        cycle.Legs[^1].Should().Match<SimulatedLeg>(l => l.Kind == LegKind.Roll && l.Strike == 98m);
        cycle.Collateral.Should().Be(9_800m);
    }

    [Fact]
    public void Run_ShouldCountTheHeldPutsCollateral_InTheCashARollMayUse()
    {
        // 10,000 cash secures the 95 put and leaves 696.85 free. Buying it back (304.40) frees its 9,500, leaving
        // 9,892.45 for the 90 put's 9,000.
        var result = BacktestEngine.Run(Inputs(10_000m), StrikeTestedRoll(90m));

        result.Cycles.Single().Legs[^1].Should().Match<SimulatedLeg>(l => l.Kind == LegKind.Roll && l.Strike == 90m);
    }

    [Fact]
    public void Run_ShouldBuyBackAndNotRoll_WhenTheCashLeftAfterTheBuyBackDoesNotSecureTheNewPut()
    {
        // 9,500 cash leaves 196.85 free; after the 304.40 buy-back frees the 9,500, 9,392.45 is left, under the 94 put's
        // 9,400. The new put's premium is not counted toward its collateral, as for any new put.
        var result = BacktestEngine.Run(Inputs(9_500m), StrikeTestedRoll(94m));

        var cycle = result.Cycles.Single();
        cycle.ClosedOn.Should().Be(Jan3);
        cycle.Legs[^1].Should().Match<SimulatedLeg>(l => l.Kind == LegKind.BuyToClose && l.Reason == CutoffKind.StrikeTested);
    }

    [Fact]
    public void Run_ShouldLeaveCashSecuringAnotherTickersPut_Untouched()
    {
        // AAA's 100 put secures 10,000 of the 15,000; BBB's 95 put needs 9,500 and only 5,295.60 is free.
        var market = new BacktestMarket(
            [Day(Jan2, 100m, "AAA"), Day(Jan2, 100m, "BBB")],
            [Put(Jan2, 100m, Feb7, 3.00m, -0.28m, "AAA"), Put(Jan2, 95m, Feb7, 2.00m, -0.25m, "BBB")],
            []);

        var result = BacktestEngine.Run(Inputs(15_000m, "AAA", "BBB"), market);

        result.Cycles.Should().ContainSingle().Which.Underlying.Should().Be("AAA");
    }

    [Fact]
    public void Run_ShouldHoldTheOption_WhenTheCashItsPutsDoNotSecureCannotPayForTheBuyBack()
    {
        // 20,000 cash. Jan 2: AAA sells its 100 put (credit 295.60) and BBB its 95 put to Feb 14 (196.85); 19,500 is
        // secured. Feb 7: AAA is assigned for 10,000. Feb 10: AAA sells its 102 call (147.475); 1,139.925 is free.
        // Feb 12: the call's stop fires, but its 2,025.65 buy-back is more than is free, so the call is held. Feb 14:
        // BBB is assigned for the 9,500 its put secured. Mar 14: AAA is called away at 102. Cash never goes below 0.
        var feb12 = new DateOnly(2025, 2, 12);
        var feb14 = new DateOnly(2025, 2, 14);
        var market = new BacktestMarket(
            [
                Day(Jan2, 104m, "AAA"), Day(Feb7, 97m, "AAA"), Day(Feb10, 99m, "AAA"), Day(feb12, 120m, "AAA"),
                Day(Mar14, 120m, "AAA"), Day(Jan2, 100m, "BBB"), Day(feb14, 90m, "BBB"),
            ],
            [
                Put(Jan2, 100m, Feb7, 3.00m, -0.28m, "AAA"),
                Call(Feb10, 102m, Mar14, 1.50m, 0.25m, "AAA"),
                Call(feb12, 102m, Mar14, 20.00m, 0.95m, "AAA"),
                Put(Jan2, 95m, feb14, 2.00m, -0.25m, "BBB"),
            ],
            []);

        var result = BacktestEngine.Run(Inputs(20_000m, "AAA", "BBB"), market);

        var aaa = result.Cycles.Single(c => c.Underlying == "AAA");
        aaa.Legs.Select(l => (l.Date, l.Kind)).Should().Equal(
            (Jan2, LegKind.SellCashSecuredPut), (Feb7, LegKind.Assignment), (Feb10, LegKind.SellCoveredCall), (Mar14, LegKind.CalledAway));
        result.Cycles.Single(c => c.Underlying == "BBB").Legs[^1].Kind.Should().Be(LegKind.Assignment);
        // Feb 14: 1,139.925 cash, AAA's shares at 120 less the call at its 20.00 mark, and BBB's shares at 90.
        result.Equity.Single(p => p.Date == feb14).Equity.Should().Be(1_139.925m + 12_000m - 2_000m + 9_000m);
        result.EndingEquity.Should().Be(1_139.925m + 10_200m + 9_000m);
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(4.9375, false)]
    [InlineData(4.93, true)]
    public void Run_ShouldSellAPut_OnlyWhenItsPremiumIsMoreThanItsCommission(double commission, bool sold)
    {
        // The 0.05 put fills at 0.049375, 4.9375 a contract. At a 10 commission it would bring in −5.0625, and its
        // assignment would take the 10,000 cash to −5.0625; at 4.9375 it brings in nothing.
        var market = new BacktestMarket([Day(Jan2, 100m), Day(Feb7, 97m)], [Put(Jan2, 100m, Feb7, 0.05m, -0.25m)], []);

        var result = BacktestEngine.Run(Inputs(10_000m, commission: (decimal)commission), market);

        if (sold)
        {
            result.Cycles.Single().Legs[^1].Kind.Should().Be(LegKind.Assignment);
            result.EndingEquity.Should().Be(0.0075m + 9_700m);
        }
        else
        {
            result.Cycles.Should().BeEmpty();
            result.EndingEquity.Should().Be(10_000m);
        }
    }

    [Fact]
    public void Run_ShouldNotSellACoveredCall_WhoseCommissionTakesAllOfItsPremium()
    {
        // The put brings in 296.25 − 10; the 0.05 call would bring in 4.9375 − 10, so the shares are held uncovered.
        var market = new BacktestMarket(
            [Day(Jan2, 100m), Day(Feb7, 97m), Day(Feb10, 99m), Day(Mar14, 98m)],
            [Put(Jan2, 100m, Feb7, 3.00m, -0.28m), Call(Feb10, 102m, Mar14, 0.05m, 0.25m)],
            []);

        var result = BacktestEngine.Run(Inputs(10_000m, commission: 10m), market);

        result.Cycles.Single().Legs.Select(l => l.Kind).Should().Equal(LegKind.SellCashSecuredPut, LegKind.Assignment);
        result.EndingEquity.Should().Be(286.25m + 9_800m);
    }

    [Fact]
    public void Run_ShouldBuyBackAndNotRoll_WhenTheNewPutsCommissionTakesAllOfItsPremium()
    {
        var result = BacktestEngine.Run(Inputs(20_000m, commission: 10m), StrikeTestedRoll(90m, rollMid: 0.05m));

        result.Cycles.Single().Legs[^1].Should().Match<SimulatedLeg>(l => l.Kind == LegKind.BuyToClose
            && l.Reason == CutoffKind.StrikeTested);
    }

    [Theory]
    [InlineData(4.36, true)]
    [InlineData(4.365, false)]
    public void Run_ShouldPayTheBuyBacksCommissionFromFreeCash_BuyingBackOnlyWhenBothFit(double mid, bool boughtBack)
    {
        // 10,000 cash and 0.975 a contract. The put brings in 296.25 − 0.975, is assigned for 10,000, and the call brings
        // in 148.125 − 0.975: 442.425 is free. Feb 12 the shares close at 103 and the 102 call's strike is tested.
        //   At 4.36 mid the buy-back is 441.45 + 0.975 = 442.425, exactly the free cash, so it is bought back.
        //   At 4.365 it is 441.95625 + 0.975 = 442.93125: the price fits but not with its commission, so it is held.
        var feb12 = new DateOnly(2025, 2, 12);
        var market = new BacktestMarket(
            [Day(Jan2, 100m), Day(Feb7, 97m), Day(Feb10, 99m), Day(feb12, 103m), Day(Mar14, 103m)],
            [
                Put(Jan2, 100m, Feb7, 3.00m, -0.28m),
                Call(Feb10, 102m, Mar14, 1.50m, 0.25m),
                Call(feb12, 102m, Mar14, (decimal)mid, 0.60m),
            ],
            []);

        var result = BacktestEngine.Run(Inputs(10_000m, commission: 0.975m), market);

        var legs = result.Cycles.Single().Legs;
        if (boughtBack)
        {
            legs[^1].Should().Match<SimulatedLeg>(l => l.Kind == LegKind.BuyToClose && l.Date == feb12
                && l.Reason == CutoffKind.StrikeTested);
            result.Equity.Single(p => p.Date == feb12).Equity.Should().Be(10_300m, "the buy-back spent every free dollar");
        }
        else
        {
            legs.Should().NotContain(l => l.Kind == LegKind.BuyToClose);
            legs[^1].Kind.Should().Be(LegKind.CalledAway);
        }
    }

    [Fact]
    public void Run_ShouldSettleAMissedExpiry_OnTheLastCloseAtOrBeforeIt()
    {
        // No session on Feb 7: the put settles on Feb 10 against Feb 6's 97, under the strike, so it is assigned.
        var feb6 = new DateOnly(2025, 2, 6);
        var market = new BacktestMarket(
            [Day(Jan2, 100m), Day(feb6, 97m), Day(Feb10, 101m)],
            [Put(Jan2, 100m, Feb7, 3.00m, -0.28m)],
            []);

        var result = BacktestEngine.Run(Inputs(20_000m), market);

        result.Cycles.Single().Legs[^1].Should().Match<SimulatedLeg>(l => l.Kind == LegKind.Assignment && l.Date == Feb10
            && l.UnderlyingClose == 97m);
        result.AssignmentCount.Should().Be(1);
    }

    [Fact]
    public void Run_ShouldCreditADividend_OnItsExDate()
    {
        var market = TwoCycles() with
        {
            Dividends = [new BacktestDividend { Underlying = Ticker, ExDate = Feb21, Cash = 0.50m, Feed = "synthetic" }],
        };

        var result = BacktestEngine.Run(Inputs(20_000m), market);

        result.Equity.Single(p => p.Date == Feb21).Equity.Should().Be(20_543.0875m);
        result.Cycles[1].Dividends.Should().Be(50m);
    }

    [Fact]
    public void Run_ShouldKeepTheShares_WhenTheCallClosesExactlyAtItsStrikeAtExpiry()
    {
        var market = new BacktestMarket(
            [Day(Jan2, 100m), Day(Feb7, 97m), Day(Feb10, 99m), Day(Mar14, 102m)],
            [Put(Jan2, 100m, Feb7, 3.00m, -0.28m), Call(Feb10, 102m, Mar14, 1.50m, 0.25m)],
            []);

        var result = BacktestEngine.Run(Inputs(20_000m), market);

        var cycle = result.Cycles.Should().ContainSingle().Subject;
        cycle.ClosedOn.Should().BeNull("the shares are still held");
        cycle.Legs[^1].Kind.Should().Be(LegKind.Expire);
        result.CalledAwayCount.Should().Be(0);
    }

    [Fact]
    public void Run_ShouldReadTheSameBar_WhenTheMarketHoldsTwoForOneKeyInEitherOrder()
    {
        // Two bars for the Jan 2 95 put and two closes for Jan 2: the higher-volume bar and the lower close are read,
        // whichever comes first.
        var quiet = Put(Jan2, 95m, Feb7, 1.60m, -0.25m);
        quiet.Volume = 1;
        var busy = Put(Jan2, 95m, Feb7, 2.00m, -0.25m);
        var market = new BacktestMarket([Day(Jan2, 101m), Day(Jan2, 100m)], [quiet, busy], []);
        var reversed = new BacktestMarket([.. market.Underlying.Reverse()], [.. market.Options.Reverse()], []);

        var first = BacktestEngine.Run(Inputs(20_000m), market);
        var second = BacktestEngine.Run(Inputs(20_000m), reversed);

        first.Cycles.Single().Legs[0].Should().Match<SimulatedLeg>(l => l.PricePerShare == 1.975m && l.UnderlyingClose == 100m);
        second.Should().BeEquivalentTo(first, o => o.WithStrictOrdering());
    }

    [Fact]
    public void Run_ShouldReadTheLowerClose_WhenTwoBarsForOneOptionHaveTheSameVolume()
    {
        var high = Put(Jan2, 95m, Feb7, 2.40m, -0.25m);
        var low = Put(Jan2, 95m, Feb7, 2.00m, -0.25m);

        var first = BacktestEngine.Run(Inputs(20_000m), new BacktestMarket([Day(Jan2, 100m)], [high, low], []));
        var second = BacktestEngine.Run(Inputs(20_000m), new BacktestMarket([Day(Jan2, 100m)], [low, high], []));

        first.Cycles.Single().Legs[0].PricePerShare.Should().Be(1.975m);
        second.Should().BeEquivalentTo(first, o => o.WithStrictOrdering());
    }

    private static BacktestMarket StrikeTestedRoll(decimal rollStrike, decimal rollMid = 2.40m) => new(
        [Day(Jan2, 100m), Day(Jan3, 95m)],
        [
            Put(Jan2, 95m, Feb7, 2.00m, -0.25m),
            Put(Jan3, 95m, Feb7, 3.00m, -0.45m),
            Put(Jan3, rollStrike, new DateOnly(2025, 2, 14), rollMid, -0.27m),
        ],
        []);

    private static BacktestInputs Inputs(decimal cash, params string[] tickers) =>
        new(tickers.Length > 0 ? tickers : [Ticker], Jan2, Mar14, cash, RuleSet.Default, Fill, SpreadPercent: 5m);

    private static BacktestInputs Inputs(decimal cash, decimal commission) =>
        Inputs(cash) with { Fill = Fill with { CommissionPerContract = commission } };

    private static BacktestMarket TwoCycles() => new(
        [
            Day(Jan2, 100m), Day(Jan3, 100m), Day(Jan6, 101m), Day(Feb7, 97m),
            Day(Feb10, 99m), Day(Feb21, 101m), Day(Mar14, 105m),
        ],
        [
            Put(Jan2, 95m, Feb7, 2.00m, -0.25m),
            Put(Jan2, 98m, Feb7, 3.40m, -0.40m),
            Put(Jan3, 95m, Feb7, 0.95m, -0.15m),
            Put(Jan6, 100m, Feb7, 3.00m, -0.28m),
            Call(Feb10, 102m, Mar14, 1.50m, 0.25m),
        ],
        [new BacktestDividend { Underlying = Ticker, ExDate = new DateOnly(2025, 2, 20), Cash = 0.50m, Feed = "synthetic" }]);

    private static BacktestUnderlyingBar Day(DateOnly date, decimal close, string ticker = Ticker) => new()
    {
        Underlying = ticker,
        Date = date,
        Open = close,
        High = close,
        Low = close,
        Close = close,
        Freshness = DataFreshness.Simulated,
        Feed = BacktestDataSettings.DefaultFeed,
    };

    private static BacktestOptionBar Put(DateOnly date, decimal strike, DateOnly expiry, decimal close, decimal delta,
        string ticker = Ticker) => Option(OptionRight.Put, date, strike, expiry, close, delta, ticker);

    private static BacktestOptionBar Call(DateOnly date, decimal strike, DateOnly expiry, decimal close, decimal delta,
        string ticker = Ticker) => Option(OptionRight.Call, date, strike, expiry, close, delta, ticker);

    private static BacktestOptionBar Option(OptionRight right, DateOnly date, decimal strike, DateOnly expiry,
        decimal close, decimal delta, string ticker = Ticker) => new()
        {
            Underlying = ticker,
            Right = right,
            Date = date,
            Strike = strike,
            Expiry = expiry,
            Close = close,
            Volume = 10,
            TradeCount = 5,
            UnderlyingClose = 100m,
            ImpliedVolatility = 0.30m,
            Delta = delta,
            Freshness = DataFreshness.Simulated,
            Feed = BacktestDataSettings.DefaultFeed,
        };
}
