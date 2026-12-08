using FluentAssertions;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Positions;

public sealed class LegSequenceTests
{
    private static readonly DateTimeOffset March2 = new(2026, 3, 2, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly March20 = new(2026, 3, 20);
    private static readonly DateOnly April17 = new(2026, 4, 17);

    private static LegInput Put(decimal strike = 110m, decimal premium = 2.10m, decimal fees = 0.65m, int contracts = 1) =>
        new(LegKind.SellCashSecuredPut, March2, fees, contracts, strike, March20, premium);

    [Fact]
    public void Resolve_ShouldGiveTheNetOfEachLeg_WhenACycleRunsToCalledAway()
    {
        var sequence = LegSequence.Resolve(
        [
            Put(),
            new LegInput(LegKind.Assignment, March2.AddDays(18), 0m),
            new LegInput(LegKind.SellCoveredCall, March2.AddDays(19), 0.65m, 1, 115m, April17, 1.80m),
            new LegInput(LegKind.CalledAway, March2.AddDays(46), 0m),
        ], focus: 3);

        sequence.Legs.Select(l => l.Net).Should().Equal(209.35m, -11_000m, 179.35m, 11_500m);
        sequence.Summary.IsClosed.Should().BeTrue();
        sequence.Summary.RealizedProfit.Should().Be(888.70m);
    }

    [Fact]
    public void Resolve_ShouldTakeTheSettledOptionsTermsAndPointAtTheLegThatOpenedIt_WhenALegSettlesTheOpenOption()
    {
        var sequence = LegSequence.Resolve([Put(contracts: 2), new LegInput(LegKind.Assignment, March2.AddDays(18), 1m)], focus: 1);

        var assignment = sequence.Legs[1];
        assignment.Right.Should().Be(OptionRight.Put);
        assignment.Strike.Should().Be(110m);
        assignment.Expiry.Should().Be(March20);
        assignment.Contracts.Should().Be(2);
        assignment.ReplacesIndex.Should().Be(0);
        assignment.Net.Should().Be(-22_001m);
        sequence.Summary.SharesHeld.Should().Be(200);
    }

    [Fact]
    public void Resolve_ShouldKeepTheRightAndNetTheBuyBack_WhenTheLegIsARoll()
    {
        var sequence = LegSequence.Resolve(
        [
            Put(),
            new LegInput(LegKind.Roll, March2.AddDays(10), 1.30m, 1, 105m, April17, 2.50m, BuyBackPerShare: 3.00m),
        ], focus: 1);

        var roll = sequence.Legs[1];
        roll.Right.Should().Be(OptionRight.Put);
        roll.ReplacesIndex.Should().Be(0);
        roll.Net.Should().Be(-51.30m);
        sequence.Summary.OpenOption!.Strike.Should().Be(105m);
    }

    [Fact]
    public void Resolve_ShouldRefuseOnTheKindField_WhenTheFocusLegCannotFollowTheLegsBeforeIt()
    {
        var act = () => LegSequence.Resolve([Put(), new LegInput(LegKind.CalledAway, March2.AddDays(5), 0m)], focus: 1);

        act.Should().Throw<PositionsException>()
            .Which.Errors.Should().ContainKey("kind")
            .WhoseValue.Should().Equal("The leg settles the wrong kind of option.");
    }

    [Fact]
    public void Resolve_ShouldNameTheLaterLeg_WhenTheFocusLegMakesALaterLegIllegal()
    {
        var act = () => LegSequence.Resolve(
        [
            Put(),
            new LegInput(LegKind.Expire, March2.AddDays(18), 0m),
            new LegInput(LegKind.Assignment, March2.AddDays(18), 0m),
        ], focus: 1);

        act.Should().Throw<PositionsException>()
            .Which.Errors.Should().ContainKey("legs")
            .WhoseValue.Should().Equal("Leg 3 (assignment): A leg follows the end of the cycle.");
    }

    [Theory]
    [InlineData(null, "2026-03-20", 1, 2.10, "strike", "Enter the strike.")]
    [InlineData(0.0, "2026-03-20", 1, 2.10, "strike", "The strike must be above 0.")]
    [InlineData(110.0, null, 1, 2.10, "expiry", "Enter the expiry.")]
    [InlineData(110.0, "2026-03-01", 1, 2.10, "expiry", "The expiry cannot be before the fill date.")]
    [InlineData(110.0, "2026-03-20", null, 2.10, "contracts", "Enter the contracts.")]
    [InlineData(110.0, "2026-03-20", 0, 2.10, "contracts", "The contracts must be at least 1.")]
    [InlineData(110.0, "2026-03-20", 1, null, "premiumPerShare", "Enter the premium per share.")]
    [InlineData(110.0, "2026-03-20", 1, -0.01, "premiumPerShare", "The premium per share cannot be negative.")]
    public void Resolve_ShouldRefuseOnTheField_WhenASoldOptionLacksAUsableTerm(
        double? strike, string? expiry, int? contracts, double? premium, string field, string message)
    {
        var leg = new LegInput(
            LegKind.SellCashSecuredPut,
            March2,
            0m,
            contracts,
            (decimal?)strike,
            expiry is null ? null : DateOnly.Parse(expiry, System.Globalization.CultureInfo.InvariantCulture),
            (decimal?)premium);

        var act = () => LegSequence.Resolve([leg], focus: 0);

        act.Should().Throw<PositionsException>().Which.Errors[field].Should().Equal(message);
    }

    [Fact]
    public void Resolve_ShouldRefuseOnTheFees_WhenTheFeesAreNegative()
    {
        var act = () => LegSequence.Resolve([Put(fees: -1m)], focus: 0);

        act.Should().Throw<PositionsException>().Which.Errors["fees"].Should().Equal("The fees cannot be negative.");
    }

    [Fact]
    public void Resolve_ShouldRefuseOnTheFees_WhenAnExpiryCarriesFees()
    {
        var act = () => LegSequence.Resolve([Put(), new LegInput(LegKind.Expire, March2.AddDays(18), 0.65m)], focus: 1);

        act.Should().Throw<PositionsException>().Which.Errors["fees"].Should().Equal("An expiry has no fees.");
    }

    [Fact]
    public void Resolve_ShouldRefuseOnTheBuyBack_WhenABuyToCloseHasNoPrice()
    {
        var act = () => LegSequence.Resolve([Put(), new LegInput(LegKind.BuyToClose, March2.AddDays(5), 0.65m, 1)], focus: 1);

        act.Should().Throw<PositionsException>()
            .Which.Errors["buyBackPerShare"].Should().Equal("Enter the buy-back price per share.");
    }

    [Fact]
    public void Resolve_ShouldReportEveryFieldAtOnce_WhenSeveralFieldsAreWrong()
    {
        var act = () => LegSequence.Resolve([new LegInput(LegKind.SellCashSecuredPut, March2, -1m)], focus: 0);

        act.Should().Throw<PositionsException>()
            .Which.Errors.Keys.Should().BeEquivalentTo("strike", "expiry", "contracts", "premiumPerShare", "fees");
    }

    [Fact]
    public void Resolve_ShouldRefuse_WhenThereAreNoLegs()
    {
        var act = () => LegSequence.Resolve([], focus: 0);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Resolve_ShouldStoreTheSalePriceAsTheStrikeAndCloseTheCycle_WhenTheSharesAreSold()
    {
        var soldAt = March2.AddDays(30);
        var sequence = LegSequence.Resolve(
        [
            Put(contracts: 2),
            new LegInput(LegKind.Assignment, March2.AddDays(18), 0m),
            new LegInput(LegKind.SharesSold, soldAt, 1.30m, SalePricePerShare: 108.40m),
        ], focus: 2);

        var sale = sequence.Legs[2];
        sale.Right.Should().Be(OptionRight.Call);
        sale.Strike.Should().Be(108.40m);
        sale.Expiry.Should().Be(MarketDate.Of(soldAt));
        sale.Contracts.Should().Be(2);
        sale.ReplacesIndex.Should().BeNull();
        sale.Net.Should().Be(21_678.70m);
        sequence.Summary.IsClosed.Should().BeTrue();
    }

    [Fact]
    public void Resolve_ShouldNameTheLegUnderLegs_WhenNoLegIsBeingEnteredAndOneCannotFollow()
    {
        var act = () => LegSequence.Resolve([Put(), new LegInput(LegKind.CalledAway, March2.AddDays(5), 0m)]);

        act.Should().Throw<PositionsException>()
            .Which.Errors.Should().ContainKey("legs")
            .WhoseValue.Should().Equal("Leg 2 (called away): The leg settles the wrong kind of option.");
    }

    [Theory]
    [InlineData(null, "Enter the sale price per share.")]
    [InlineData("0", "The sale price per share must be above 0.")]
    public void Resolve_ShouldRefuseOnTheSalePrice_WhenTheSalePriceIsMissingOrNotPositive(string? price, string message)
    {
        var act = () => LegSequence.Resolve(
        [
            Put(),
            new LegInput(LegKind.Assignment, March2.AddDays(18), 0m),
            new LegInput(LegKind.SharesSold, March2.AddDays(30), 0m, SalePricePerShare: price is null ? null : decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture)),
        ], focus: 2);

        act.Should().Throw<PositionsException>()
            .Which.Errors.Should().ContainKey("salePricePerShare")
            .WhoseValue.Should().Equal(message);
    }

    // the settled contracts are netted, and the rest stays open, still opened by the put.
    [Fact]
    public void Resolve_ShouldNetTheSettledContractsAndKeepPointingAtThePut_WhenAPutIsAssignedInPart()
    {
        var sequence = LegSequence.Resolve(
        [
            Put(contracts: 3),
            new LegInput(LegKind.Assignment, March2.AddDays(18), 1m, Contracts: 1),
            new LegInput(LegKind.Expire, March2.AddDays(18), 0m),
        ], focus: 2);

        sequence.Legs[1].Contracts.Should().Be(1);
        sequence.Legs[1].Net.Should().Be(-11_001m);
        sequence.Legs[2].Contracts.Should().Be(2);
        sequence.Legs[2].ReplacesIndex.Should().Be(0);
        sequence.Summary.SharesHeld.Should().Be(100);
        sequence.Summary.OpenOption.Should().BeNull();
    }

    [Theory]
    [InlineData(LegKind.Assignment)]
    [InlineData(LegKind.Expire)]
    [InlineData(LegKind.CalledAway)]
    public void Resolve_ShouldRefuseOnContracts_WhenASettlingLegNamesFewerThanOne(LegKind kind)
    {
        var act = () => LegSequence.Resolve([Put(), new LegInput(kind, March2.AddDays(18), 0m, Contracts: 0)], focus: 1);

        act.Should().Throw<PositionsException>().Which.Errors.Should().ContainKey("contracts");
    }

    [Theory]
    [InlineData(LegKind.Assignment)]
    [InlineData(LegKind.Expire)]
    public void Resolve_ShouldRefuseOnContracts_WhenALegSettlesMoreThanAreOpen(LegKind kind)
    {
        var act = () => LegSequence.Resolve([Put(contracts: 2), new LegInput(kind, March2.AddDays(18), 0m, Contracts: 3)], focus: 1);

        act.Should().Throw<PositionsException>().Which.Errors["contracts"]
            .Should().Equal("Only 2 contract(s) are open; the leg cannot settle 3.");
    }

    [Fact]
    public void Resolve_ShouldRefuseOnContracts_WhenABuyBackSettlesMoreThanAreOpen()
    {
        var act = () => LegSequence.Resolve(
            [Put(contracts: 2), new LegInput(LegKind.BuyToClose, March2.AddDays(5), 0m, 3, BuyBackPerShare: 0.50m)], focus: 1);

        act.Should().Throw<PositionsException>().Which.Errors.Should().ContainKey("contracts");
    }
}
