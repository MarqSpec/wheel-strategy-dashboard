using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Rules;

// reference: REQUIREMENTS.md FR-9, FR-11, Glossary (max profit, cutoff);
public class CutoffsTests
{
    private static readonly DateOnly AsOf = new(2026, 3, 2);

    // A put sold for 2.00 at a 50 strike, 35 days from expiry.
    private static readonly OpenOption Put = new(OptionRight.Put, Strike: 50m, Expiry: AsOf.AddDays(35), Contracts: 1, PremiumPerShare: 2.00m);

    private readonly Cutoffs _cutoffs = new();

    [Fact]
    public void Evaluate_ShouldPlaceProfitTakeAtHalfThePremium_WhenDefaultsApply()
    {
        var status = _cutoffs.Evaluate(Put, AsOf, underlyingPrice: 55m, optionPrice: 1.50m);

        status.For(CutoffKind.ProfitTake).Level.Should().Be(1.00m);
    }

    [Fact]
    public void Evaluate_ShouldHitProfitTake_WhenBuyBackPriceEqualsTheLevel()
    {
        var status = _cutoffs.Evaluate(Put, AsOf, underlyingPrice: 55m, optionPrice: 1.00m);

        status.For(CutoffKind.ProfitTake).Hit.Should().BeTrue();
    }

    [Fact]
    public void Evaluate_ShouldNotHitProfitTake_WhenBuyBackPriceIsOneCentAboveTheLevel()
    {
        var status = _cutoffs.Evaluate(Put, AsOf, underlyingPrice: 55m, optionPrice: 1.01m);

        status.For(CutoffKind.ProfitTake).Hit.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_ShouldReportUnknownProfitTake_WhenTheOptionPriceIsMissing()
    {
        var status = _cutoffs.Evaluate(Put, AsOf, underlyingPrice: 55m, optionPrice: null);

        status.For(CutoffKind.ProfitTake).Hit.Should().BeNull();
    }

    [Fact]
    public void Evaluate_ShouldNotApplyProfitTake_WhenThePremiumIsZero()
    {
        var status = _cutoffs.Evaluate(Put with { PremiumPerShare = 0m }, AsOf, underlyingPrice: 55m, optionPrice: 0m);

        status.For(CutoffKind.ProfitTake).Should().Be(new CutoffLevel(CutoffKind.ProfitTake, null, null));
    }

    [Fact]
    public void Evaluate_ShouldHitRollAtDte_WhenDaysToExpiryEqualsTheThreshold()
    {
        var status = _cutoffs.Evaluate(Put with { Expiry = AsOf.AddDays(21) }, AsOf, underlyingPrice: 55m, optionPrice: 1.50m);

        status.For(CutoffKind.RollAtDaysToExpiry).Hit.Should().BeTrue();
    }

    [Fact]
    public void Evaluate_ShouldNotHitRollAtDte_WhenDaysToExpiryIsOneAboveTheThreshold()
    {
        var status = _cutoffs.Evaluate(Put with { Expiry = AsOf.AddDays(22) }, AsOf, underlyingPrice: 55m, optionPrice: 1.50m);

        status.For(CutoffKind.RollAtDaysToExpiry).Hit.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_ShouldHitStrikeTested_WhenTheUnderlyingReachesAPutsStrike()
    {
        var status = _cutoffs.Evaluate(Put, AsOf, underlyingPrice: 50m, optionPrice: 1.50m);

        status.For(CutoffKind.StrikeTested).Hit.Should().BeTrue();
    }

    [Fact]
    public void Evaluate_ShouldNotHitStrikeTested_WhenTheUnderlyingIsOneCentAboveAPutsStrike()
    {
        var status = _cutoffs.Evaluate(Put, AsOf, underlyingPrice: 50.01m, optionPrice: 1.50m);

        status.For(CutoffKind.StrikeTested).Hit.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_ShouldHitStrikeTested_WhenTheUnderlyingReachesACallsStrike()
    {
        var call = Put with { Right = OptionRight.Call, Strike = 52m };

        var status = _cutoffs.Evaluate(call, AsOf, underlyingPrice: 52m, optionPrice: 1.50m);

        status.For(CutoffKind.StrikeTested).Hit.Should().BeTrue();
    }

    [Fact]
    public void Evaluate_ShouldNotHitStrikeTested_WhenTheUnderlyingIsOneCentBelowACallsStrike()
    {
        var call = Put with { Right = OptionRight.Call, Strike = 52m };

        var status = _cutoffs.Evaluate(call, AsOf, underlyingPrice: 51.99m, optionPrice: 1.50m);

        status.For(CutoffKind.StrikeTested).Hit.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_ShouldNeverHitStrikeTested_WhenTheCutoffIsOff()
    {
        var cutoffs = new Cutoffs { RollWhenStrikeTested = false };

        var status = cutoffs.Evaluate(Put, AsOf, underlyingPrice: 40m, optionPrice: 1.50m);

        status.For(CutoffKind.StrikeTested).Hit.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_ShouldReportUnknownStrikeTested_WhenTheUnderlyingPriceIsMissing()
    {
        var status = _cutoffs.Evaluate(Put, AsOf, underlyingPrice: null, optionPrice: 1.50m);

        status.For(CutoffKind.StrikeTested).Hit.Should().BeNull();
    }

    [Fact]
    public void Evaluate_ShouldPlaceStopLossAtThreeTimesThePremium_WhenTheMultipleIsTwo()
    {
        var status = _cutoffs.Evaluate(Put, AsOf, underlyingPrice: 55m, optionPrice: 1.50m);

        status.For(CutoffKind.StopLoss).Level.Should().Be(6.00m);
    }

    [Fact]
    public void Evaluate_ShouldNotHitStopLoss_WhenTheLossEqualsTheMultipleOfPremium()
    {
        // Bought back at 6.00 on a 2.00 premium: a 4.00 loss, exactly 2 × premium, which does not exceed it.
        var status = _cutoffs.Evaluate(Put, AsOf, underlyingPrice: 45m, optionPrice: 6.00m);

        status.For(CutoffKind.StopLoss).Hit.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_ShouldHitStopLoss_WhenTheLossExceedsTheMultipleOfPremium()
    {
        var status = _cutoffs.Evaluate(Put, AsOf, underlyingPrice: 45m, optionPrice: 6.01m);

        status.For(CutoffKind.StopLoss).Hit.Should().BeTrue();
    }

    [Fact]
    public void Evaluate_ShouldNotApplyStopLoss_WhenThePremiumIsZero()
    {
        var status = _cutoffs.Evaluate(Put with { PremiumPerShare = 0m }, AsOf, underlyingPrice: 45m, optionPrice: 6.01m);

        status.For(CutoffKind.StopLoss).Should().Be(new CutoffLevel(CutoffKind.StopLoss, null, null));
    }

    [Fact]
    public void Evaluate_ShouldListFiredCutoffsInOrder_WhenSeveralHaveFired()
    {
        // 10 days out, the underlying through the strike, the option at 6.50: roll, tested and stop all fire.
        var status = _cutoffs.Evaluate(Put with { Expiry = AsOf.AddDays(10) }, AsOf, underlyingPrice: 44m, optionPrice: 6.50m);

        status.Fired.Should().Equal(CutoffKind.RollAtDaysToExpiry, CutoffKind.StrikeTested, CutoffKind.StopLoss);
    }

    [Fact]
    public void Evaluate_ShouldReturnOneLevelPerCutoff_WhenEvaluated()
    {
        var status = _cutoffs.Evaluate(Put, AsOf, underlyingPrice: 55m, optionPrice: 1.50m);

        status.Levels.Select(level => level.Kind).Should().Equal(Enum.GetValues<CutoffKind>());
    }

    [Fact]
    public void Evaluate_ShouldMeasureTheRolledOption_WhenTheOptionWasRolled()
    {
        // After a roll the open option is the one sold in the roll, at its own premium.
        var rolled = Put with { Strike = 48m, Expiry = AsOf.AddDays(40), PremiumPerShare = 2.30m };

        var status = _cutoffs.Evaluate(rolled, AsOf, underlyingPrice: 49m, optionPrice: 2.00m);

        status.For(CutoffKind.ProfitTake).Level.Should().Be(1.15m);
    }
}
