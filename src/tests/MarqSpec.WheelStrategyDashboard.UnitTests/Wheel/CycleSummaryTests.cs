using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Wheel;

// reference: REQUIREMENTS.md Glossary (cost basis, breakeven, cycle);
public class CycleSummaryTests
{
    private static readonly DateOnly March = new(2026, 3, 20);
    private static readonly DateOnly April = new(2026, 4, 17);
    private static readonly DateOnly May = new(2026, 5, 15);
    private static readonly DateOnly June = new(2026, 6, 19);

    [Fact]
    public void Of_ShouldOpenThePutAndPlaceBreakevenBelowTheStrike_WhenOnlyAPutIsSold()
    {
        var summary = CycleSummary.Of([CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m)]);

        summary.Should().BeEquivalentTo(new
        {
            NetPremium = 100m,
            SharesHeld = 0,
            SharesAssigned = 0,
            OpenOption = new OpenOption(OptionRight.Put, 50m, March, 1, 1.00m),
            CostBasis = (decimal?)null,
            Breakeven = 49m,
            IsClosed = false,
            RealizedProfit = (decimal?)null,
        });
    }

    [Fact]
    public void Of_ShouldOpenTheNewPutAndKeepNetPremium_WhenARollChangesStrikeAndExpiry()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.Roll(1, buyBackPerShare: 1.80m, newStrike: 48m, newExpiry: April, newPremiumPerShare: 2.30m, fees: 0m),
        ]);

        summary.OpenOption.Should().Be(new OpenOption(OptionRight.Put, 48m, April, 1, 2.30m));
        summary.NetPremium.Should().Be(150m);
        summary.Breakeven.Should().Be(46.50m);
    }

    [Fact]
    public void Of_ShouldCountTheRollsCreditInCostBasis_WhenTheRolledPutIsAssigned()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.Roll(1, buyBackPerShare: 1.80m, newStrike: 48m, newExpiry: April, newPremiumPerShare: 2.30m, fees: 0m),
            CycleLeg.Assignment(fees: 0m),
        ]);

        summary.SharesHeld.Should().Be(100);
        summary.CostBasis.Should().Be(46.50m);
        summary.Breakeven.Should().Be(46.50m);
        summary.OpenOption.Should().BeNull();
    }

    [Fact]
    public void Of_ShouldSubtractEveryPremiumFromCostBasis_WhenSeveralCoveredCallsAreSold()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.Assignment(fees: 0m),
            CycleLeg.SellCoveredCall(52m, April, 1, 0.70m, 0m),
            CycleLeg.Expire(),
            CycleLeg.SellCoveredCall(51m, May, 1, 0.70m, 0m),
        ]);

        summary.CostBasis.Should().Be(47.60m);
        summary.OpenOption.Should().Be(new OpenOption(OptionRight.Call, 51m, May, 1, 0.70m));
        summary.IsClosed.Should().BeFalse();
    }

    [Fact]
    public void Of_ShouldRealizeALoss_WhenSharesAreCalledAwayBelowCostBasis()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.Assignment(fees: 0m),
            CycleLeg.SellCoveredCall(46.50m, April, 1, 0.50m, 0m),
            CycleLeg.CalledAway(fees: 0m),
        ]);

        summary.CostBasis.Should().Be(48.50m);
        summary.IsClosed.Should().BeTrue();
        summary.SharesHeld.Should().Be(0);
        summary.RealizedProfit.Should().Be(-200m);
        summary.Breakeven.Should().BeNull();
    }

    [Fact]
    public void Of_ShouldRealizeTheCallsStrikeGain_WhenSharesAreCalledAwayAboveTheAssignmentStrike()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.Assignment(fees: 0m),
            CycleLeg.SellCoveredCall(52m, April, 1, 0.60m, 0m),
            CycleLeg.CalledAway(fees: 0m),
        ]);

        summary.RealizedProfit.Should().Be(360m);
    }

    [Fact]
    public void Of_ShouldMakeCostBasisTheStrike_WhenNoPremiumAndNoFees()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 0m, 0m),
            CycleLeg.Assignment(fees: 0m),
        ]);

        summary.NetPremium.Should().Be(0m);
        summary.CostBasis.Should().Be(50m);
    }

    [Fact]
    public void Of_ShouldPlaceBreakevenAtTheStrike_WhenThePutWasSoldForZero()
    {
        var summary = CycleSummary.Of([CycleLeg.SellCashSecuredPut(50m, March, 1, 0m, 0m)]);

        summary.Breakeven.Should().Be(50m);
    }

    [Fact]
    public void Of_ShouldRaiseCostBasisAboveTheStrike_WhenFeesExceedAZeroPremium()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 0m, 0.65m),
            CycleLeg.Assignment(fees: 0m),
        ]);

        summary.CostBasis.Should().Be(50.0065m);
    }

    [Fact]
    public void Of_ShouldNetEveryLegsFees_WhenEachLegPaysFees()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0.65m),
            CycleLeg.Roll(1, buyBackPerShare: 0.50m, newStrike: 50m, newExpiry: April, newPremiumPerShare: 1.00m, fees: 1.30m),
            CycleLeg.Assignment(fees: 5m),
            CycleLeg.SellCoveredCall(52m, May, 1, 0.80m, 0.65m),
            CycleLeg.BuyToClose(1, pricePerShare: 0.20m, fees: 0.65m),
        ]);

        // 100 − 0.65 + 50 − 1.30 − 5 + 80 − 0.65 − 20 − 0.65 = 201.75 net, over 100 shares assigned at 50.
        summary.NetPremium.Should().Be(201.75m);
        summary.CostBasis.Should().Be(47.9825m);
    }

    [Fact]
    public void Of_ShouldCloseTheCycleAndRealizeThePremium_WhenThePutExpiresUnassigned()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0.65m),
            CycleLeg.Expire(),
        ]);

        summary.IsClosed.Should().BeTrue();
        summary.RealizedProfit.Should().Be(99.35m);
        summary.CostBasis.Should().BeNull();
        summary.Breakeven.Should().BeNull();
    }

    [Fact]
    public void Of_ShouldCloseTheCycle_WhenThePutIsBoughtBackAtTheProfitTake()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 2.00m, 0m),
            CycleLeg.BuyToClose(1, pricePerShare: 1.00m, fees: 0m),
        ]);

        summary.IsClosed.Should().BeTrue();
        summary.RealizedProfit.Should().Be(100m);
    }

    [Fact]
    public void Of_ShouldSpreadNetPremiumOverEveryShare_WhenTwoContractsAreAssigned()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 2, 1.00m, 0m),
            CycleLeg.Assignment(fees: 0m),
        ]);

        summary.SharesAssigned.Should().Be(200);
        summary.CostBasis.Should().Be(49m);
    }

    [Fact]
    public void Of_ShouldKeepTheCycleOpen_WhenOnlySomeSharesAreCalledAway()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 2, 1.00m, 0m),
            CycleLeg.Assignment(fees: 0m),
            CycleLeg.SellCoveredCall(52m, April, 1, 0.50m, 0m),
            CycleLeg.CalledAway(fees: 0m),
        ]);

        summary.SharesHeld.Should().Be(100);
        summary.IsClosed.Should().BeFalse();
        summary.RealizedProfit.Should().BeNull();
    }

    [Fact]
    public void Of_ShouldKeepTheSharesHeld_WhenACoveredCallExpires()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.Assignment(fees: 0m),
            CycleLeg.SellCoveredCall(52m, April, 1, 0.50m, 0m),
            CycleLeg.Expire(),
        ]);

        summary.SharesHeld.Should().Be(100);
        summary.IsClosed.Should().BeFalse();
        summary.OpenOption.Should().BeNull();
    }

    [Fact]
    public void Of_ShouldThrow_WhenThereAreNoLegs()
    {
        var act = () => CycleSummary.Of([]);

        act.Should().Throw<ArgumentException>().WithParameterName("legs");
    }

    [Fact]
    public void Of_ShouldThrow_WhenTheFirstLegIsNotACashSecuredPut()
    {
        var act = () => CycleSummary.Of([CycleLeg.SellCoveredCall(52m, April, 1, 0.50m, 0m)]);

        act.Should().Throw<ArgumentException>().WithParameterName("legs");
    }

    [Fact]
    public void Of_ShouldThrow_WhenALegFollowsTheEndOfTheCycle()
    {
        var act = () => CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.Expire(),
            CycleLeg.Expire(),
        ]);

        act.Should().Throw<ArgumentException>().WithParameterName("legs");
    }

    [Fact]
    public void Of_ShouldThrow_WhenACoveredCallCoversMoreSharesThanAreHeld()
    {
        var act = () => CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.Assignment(fees: 0m),
            CycleLeg.SellCoveredCall(52m, April, 2, 0.50m, 0m),
        ]);

        act.Should().Throw<ArgumentException>().WithParameterName("legs");
    }

    [Fact]
    public void Of_ShouldThrow_WhenACoveredCallIsSoldWhileThePutIsOpen()
    {
        var act = () => CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.SellCoveredCall(52m, April, 1, 0.50m, 0m),
        ]);

        act.Should().Throw<ArgumentException>().WithParameterName("legs");
    }

    [Fact]
    public void Of_ShouldThrow_WhenABuyBackDoesNotMatchTheOpenContracts()
    {
        var act = () => CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 2, 1.00m, 0m),
            CycleLeg.BuyToClose(1, pricePerShare: 0.50m, fees: 0m),
        ]);

        act.Should().Throw<ArgumentException>().WithParameterName("legs");
    }

    [Fact]
    public void Of_ShouldThrow_WhenSharesAreCalledAwayWhileAPutIsOpen()
    {
        var act = () => CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.CalledAway(fees: 0m),
        ]);

        act.Should().Throw<ArgumentException>().WithParameterName("legs");
    }

    [Fact]
    public void Of_ShouldThrow_WhenASecondCashSecuredPutIsSold()
    {
        var act = () => CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.SellCashSecuredPut(48m, June, 1, 1.00m, 0m),
        ]);

        act.Should().Throw<ArgumentException>().WithParameterName("legs");
    }

    [Fact]
    public void Of_ShouldThrow_WhenAnAssignmentFollowsWithNothingOpen()
    {
        var act = () => CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.Assignment(fees: 0m),
            CycleLeg.Assignment(fees: 0m),
        ]);

        act.Should().Throw<ArgumentException>().WithParameterName("legs");
    }

    [Fact]
    public void TryOf_ShouldReturnTheSentenceOfTheRefusal_WhenACoveredCallCoversMoreSharesThanAreHeld()
    {
        var ok = CycleSummary.TryOf(
            [
                CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
                CycleLeg.Assignment(fees: 0m),
                CycleLeg.SellCoveredCall(55m, April, 2, 1.00m, 0m),
            ],
            out var summary,
            out var error);

        ok.Should().BeFalse();
        summary.Should().BeNull();
        error.Should().Be("A covered call covers more shares than the cycle holds.");
    }

    [Fact]
    public void TryOf_ShouldReturnTheSummary_WhenTheLegsAreLegal()
    {
        var ok = CycleSummary.TryOf([CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m)], out var summary, out var error);

        ok.Should().BeTrue();
        error.Should().BeNull();
        summary!.Breakeven.Should().Be(49m);
    }

    [Fact]
    public void TryOf_ShouldRefuse_WhenThereAreNoLegs()
    {
        CycleSummary.TryOf([], out _, out var error).Should().BeFalse();

        error.Should().Be("A cycle needs at least one leg.");
    }

    [Fact]
    public void SellCashSecuredPut_ShouldThrow_WhenThePremiumIsNegative()
    {
        var act = () => CycleLeg.SellCashSecuredPut(50m, March, 1, -0.01m, 0m);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("premiumPerShare");
    }

    [Fact]
    public void Of_ShouldCloseAndRealizeTheSalePrice_WhenTheSharesHeldAreSold()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.Assignment(fees: 0m),
            CycleLeg.SellCoveredCall(52m, April, 1, 0.60m, 0m),
            CycleLeg.Expire(),
            CycleLeg.SharesSold(pricePerShare: 47.25m, fees: 1.00m),
        ]);

        summary.IsClosed.Should().BeTrue();
        summary.SharesHeld.Should().Be(0);
        summary.OpenOption.Should().BeNull();
        summary.RealizedProfit.Should().Be(-116m);
        summary.Breakeven.Should().BeNull();
    }

    [Fact]
    public void Of_ShouldSellEveryShareHeld_WhenTwoContractsWereAssigned()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 2, 1.00m, 0.65m),
            CycleLeg.Assignment(fees: 0m),
            CycleLeg.SharesSold(pricePerShare: 48.40m, fees: 1.30m),
        ]);

        // 200 shares: the put's 200 less 0.65 in fees, the sale's 9,680 less 1.30, the shares' 10,000.
        summary.IsClosed.Should().BeTrue();
        summary.SharesHeld.Should().Be(0);
        summary.RealizedProfit.Should().Be(199.35m + 9_680m - 1.30m - 10_000m);
    }

    [Fact]
    public void Of_ShouldSellTheSharesLeft_WhenSomeWereCalledAwayFirst()
    {
        var summary = CycleSummary.Of(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 2, 1.00m, 0m),
            CycleLeg.Assignment(fees: 0m),
            CycleLeg.SellCoveredCall(52m, April, 1, 0.50m, 0m),
            CycleLeg.CalledAway(fees: 0m),
            CycleLeg.SharesSold(pricePerShare: 51m, fees: 0m),
        ]);

        summary.IsClosed.Should().BeTrue();
        summary.RealizedProfit.Should().Be(550m);
    }

    [Fact]
    public void TryOf_ShouldRefuseTheSale_WhenACoveredCallIsOpen()
    {
        var ok = CycleSummary.TryOf(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.Assignment(fees: 0m),
            CycleLeg.SellCoveredCall(52m, April, 1, 0.60m, 0m),
            CycleLeg.SharesSold(pricePerShare: 51m, fees: 0m),
        ], out _, out var error);

        ok.Should().BeFalse();
        error.Should().Be("The shares are sold while a covered call is open; buy it back or let it expire first.");
    }

    [Fact]
    public void TryOf_ShouldRefuseTheSale_WhenNoSharesAreHeld()
    {
        var ok = CycleSummary.TryOf(
        [
            CycleLeg.SellCashSecuredPut(50m, March, 1, 1.00m, 0m),
            CycleLeg.SharesSold(pricePerShare: 51m, fees: 0m),
        ], out _, out var error);

        ok.Should().BeFalse();
        error.Should().Be("The cycle holds no shares to sell.");
    }
}
