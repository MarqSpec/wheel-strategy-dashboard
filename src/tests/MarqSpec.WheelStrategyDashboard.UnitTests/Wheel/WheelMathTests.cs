using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Wheel;

// reference: REQUIREMENTS.md Glossary (collateral, premium, mid, spread %, annualized return); FR-2, FR-3, FR-11
public class WheelMathTests
{
    [Fact]
    public void Collateral_ShouldBeHundredTimesStrikeTimesContracts_WhenGivenStrikeAndContracts()
    {
        var collateral = WheelMath.Collateral(strike: 47.5m, contracts: 2);

        collateral.Should().Be(9_500m);
    }

    [Fact]
    public void Collateral_ShouldThrow_WhenContractsIsZero()
    {
        var act = () => WheelMath.Collateral(strike: 50m, contracts: 0);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("contracts");
    }

    [Fact]
    public void Collateral_ShouldThrow_WhenStrikeIsNegative()
    {
        var act = () => WheelMath.Collateral(strike: -1m, contracts: 1);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("strike");
    }

    [Fact]
    public void FitsBudget_ShouldBeTrue_WhenCollateralEqualsCash()
    {
        var fits = WheelMath.FitsBudget(strike: 50m, contracts: 1, cash: 5_000m);

        fits.Should().BeTrue();
    }

    [Fact]
    public void FitsBudget_ShouldBeTrue_WhenCollateralIsBelowCash()
    {
        var fits = WheelMath.FitsBudget(strike: 49.99m, contracts: 1, cash: 5_000m);

        fits.Should().BeTrue();
    }

    [Fact]
    public void FitsBudget_ShouldBeFalse_WhenCollateralExceedsCashByOneDollar()
    {
        var fits = WheelMath.FitsBudget(strike: 50.01m, contracts: 1, cash: 5_000m);

        fits.Should().BeFalse();
    }

    [Fact]
    public void FitsBudget_ShouldThrow_WhenCashIsNegative()
    {
        var act = () => WheelMath.FitsBudget(strike: 50m, contracts: 1, cash: -0.01m);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("cash");
    }

    [Fact]
    public void Credit_ShouldBePremiumTimesHundredTimesContractsLessFees_WhenFeesArePaid()
    {
        var credit = WheelMath.Credit(premiumPerShare: 1.25m, contracts: 2, fees: 1.30m);

        credit.Should().Be(248.70m);
    }

    [Fact]
    public void Credit_ShouldBeNegative_WhenPremiumIsZeroAndFeesArePaid()
    {
        var credit = WheelMath.Credit(premiumPerShare: 0m, contracts: 1, fees: 0.65m);

        credit.Should().Be(-0.65m);
    }

    [Fact]
    public void Credit_ShouldThrow_WhenFeesAreNegative()
    {
        var act = () => WheelMath.Credit(premiumPerShare: 1m, contracts: 1, fees: -0.01m);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("fees");
    }

    [Fact]
    public void Mid_ShouldBeAverageOfBidAndAsk_WhenQuoteIsComplete()
    {
        var mid = WheelMath.Mid(bid: 0.95m, ask: 1.15m);

        mid.Should().Be(1.05m);
    }

    [Fact]
    public void Mid_ShouldBeNull_WhenBidIsMissing()
    {
        var mid = WheelMath.Mid(bid: null, ask: 1.15m);

        mid.Should().BeNull();
    }

    [Fact]
    public void Mid_ShouldBeNull_WhenAskIsBelowBid()
    {
        var mid = WheelMath.Mid(bid: 1.15m, ask: 0.95m);

        mid.Should().BeNull();
    }

    [Fact]
    public void SpreadPercent_ShouldBeSpreadOverMidTimesHundred_WhenQuoteIsComplete()
    {
        var spread = WheelMath.SpreadPercent(bid: 0.95m, ask: 1.05m);

        spread.Should().Be(10m);
    }

    [Fact]
    public void SpreadPercent_ShouldBeNull_WhenMidIsZero()
    {
        var spread = WheelMath.SpreadPercent(bid: 0m, ask: 0m);

        spread.Should().BeNull();
    }

    [Fact]
    public void SpreadPercent_ShouldBeNull_WhenAskIsMissing()
    {
        var spread = WheelMath.SpreadPercent(bid: 0.95m, ask: null);

        spread.Should().BeNull();
    }

    [Fact]
    public void AnnualizedReturn_ShouldBePremiumOverCapitalTimes365OverDte_WhenInputsAreValid()
    {
        var annualized = WheelMath.AnnualizedReturn(premium: 100m, capital: 5_000m, daysToExpiry: 73);

        annualized.Should().Be(0.1m);
    }

    [Fact]
    public void AnnualizedReturn_ShouldBeZero_WhenPremiumIsZero()
    {
        var annualized = WheelMath.AnnualizedReturn(premium: 0m, capital: 5_000m, daysToExpiry: 30);

        annualized.Should().Be(0m);
    }

    [Fact]
    public void AnnualizedReturn_ShouldBeNull_WhenDaysToExpiryIsZero()
    {
        var annualized = WheelMath.AnnualizedReturn(premium: 100m, capital: 5_000m, daysToExpiry: 0);

        annualized.Should().BeNull();
    }

    [Fact]
    public void AnnualizedReturn_ShouldBeNull_WhenCapitalIsZero()
    {
        var annualized = WheelMath.AnnualizedReturn(premium: 100m, capital: 0m, daysToExpiry: 30);

        annualized.Should().BeNull();
    }

    [Fact]
    public void CashSecuredPutAnnualizedReturn_ShouldUseCollateralAsCapital_WhenNoFeesArePaid()
    {
        var annualized = WheelMath.CashSecuredPutAnnualizedReturn(
            premiumPerShare: 1.00m, strike: 50m, contracts: 1, daysToExpiry: 73, fees: 0m);

        annualized.Should().Be(0.1m);
    }

    [Fact]
    public void CashSecuredPutAnnualizedReturn_ShouldBeNetOfFees_WhenFeesArePaid()
    {
        var annualized = WheelMath.CashSecuredPutAnnualizedReturn(
            premiumPerShare: 1.00m, strike: 50m, contracts: 1, daysToExpiry: 73, fees: 0.65m);

        annualized.Should().Be(0.09935m);
    }

    // reference: ARCHITECTURE.md D-27;
    [Fact]
    public void CoveredCallAnnualizedReturn_ShouldUseAssignmentStrikeAsCapital_WhenSharesWereAssigned()
    {
        var annualized = WheelMath.CoveredCallAnnualizedReturn(
            premiumPerShare: 0.50m, assignmentStrike: 50m, contracts: 1, daysToExpiry: 73, fees: 0m);

        annualized.Should().Be(0.05m);
    }

    [Fact]
    public void CoveredCallAnnualizedReturn_ShouldBeNetOfFees_WhenFeesArePaid()
    {
        // 50.00 − 0.65 = 49.35 credit on 5,000 of capital over 73 days: 49.35 ÷ 5,000 × 5.
        var annualized = WheelMath.CoveredCallAnnualizedReturn(
            premiumPerShare: 0.50m, assignmentStrike: 50m, contracts: 1, daysToExpiry: 73, fees: 0.65m);

        annualized.Should().Be(0.04935m);
    }
}
