using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Backtest;

// The IV and delta each cached option bar carries (FR-13.4, FR-13.5): Black-Scholes values from Hull's textbook, a round trip
// from a price back to the volatility that made it, and the bars whose IV is unknown.
public class BarGreeksTests
{
    private static readonly DateOnly Day = new(2026, 1, 2);

    [Theory]
    [InlineData(0, 0.5)]
    [InlineData(1, 0.841344746068543)]
    [InlineData(-1, 0.158655253931457)]
    [InlineData(1.96, 0.975002104851780)]
    [InlineData(-3.5, 0.000232629079035525)]
    public void NormalCdf_ShouldMatchTheTabulatedValue_WhenGivenAPoint(double x, double expected)
    {
        BarGreeks.NormalCdf(x).Should().BeApproximately(expected, 1e-12);
    }

    [Theory]
    [InlineData(OptionRight.Call, 10.4506, 0.6368)]
    [InlineData(OptionRight.Put, 5.5735, -0.3632)]
    public void Price_ShouldMatchTheTextbookValue_WhenTheOptionIsAtTheMoney(OptionRight right, double price, double delta)
    {
        var result = BarGreeks.Price(right, spot: 100, strike: 100, years: 1, rate: 0.05, volatility: 0.2);

        result.Price.Should().BeApproximately(price, 0.0001);
        result.Delta.Should().BeApproximately(delta, 0.0001);
    }

    [Fact]
    public void EscrowedSpot_ShouldSubtractEachDividendDiscounted_WhenDividendsFallBeforeExpiry()
    {
        // Hull, Example 15.12: S=40, dividends of 0.50 in 2 and 5 months, r=9%; the call at K=40, sigma=30%, T=0.5 is 3.67.
        var spot = BarGreeks.EscrowedSpot(40, rate: 0.09, [(2.0 / 12, 0.5), (5.0 / 12, 0.5)]);
        var call = BarGreeks.Price(OptionRight.Call, spot, strike: 40, years: 0.5, rate: 0.09, volatility: 0.3);

        spot.Should().BeApproximately(39.0259, 0.0001);
        call.Price.Should().BeApproximately(3.67, 0.005);
    }

    [Theory]
    [InlineData(OptionRight.Put, 95, 0.25)]
    [InlineData(OptionRight.Put, 110, 0.40)]
    [InlineData(OptionRight.Call, 105, 0.18)]
    public void Solve_ShouldRecoverTheVolatilityThatPricedTheBar_WhenTheCloseIsABlackScholesPrice(
        OptionRight right, double strike, double volatility)
    {
        var expiry = Day.AddDays(35);
        var years = 35 / 365.0;
        var (price, delta) = BarGreeks.Price(right, 100, strike, years, 0.04, volatility);

        var result = BarGreeks.Solve(Bar(right, (decimal)strike, expiry, Math.Round((decimal)price, 4), 100m), 0.04, []);

        result.ImpliedVolatility.Should().NotBeNull();
        ((double)result.ImpliedVolatility!.Value).Should().BeApproximately(volatility, 0.0005);
        ((double)result.Delta!.Value).Should().BeApproximately(delta, 0.0005);
    }

    [Fact]
    public void Solve_ShouldTakeTheDividendsOffTheSpot_WhenAnExDateFallsBeforeExpiry()
    {
        var expiry = Day.AddDays(91);
        var years = 91 / 365.0;
        var dividends = new[] { new ExDividend(Day.AddDays(30), 2.00m), new ExDividend(Day.AddDays(120), 2.00m) };
        var spot = BarGreeks.EscrowedSpot(100, 0.04, [(30 / 365.0, 2.0)]);
        var (price, delta) = BarGreeks.Price(OptionRight.Put, spot, 95, years, 0.04, 0.30);

        var result = BarGreeks.Solve(Bar(OptionRight.Put, 95m, expiry, Math.Round((decimal)price, 4), 100m), 0.04, dividends);

        ((double)result.ImpliedVolatility!.Value).Should().BeApproximately(0.30, 0.0005);
        ((double)result.Delta!.Value).Should().BeApproximately(delta, 0.0005);
    }

    [Fact]
    public void Solve_ShouldIgnoreADividendWhoseExDateIsTheBarsOwnDay_WhenTheCloseIsAlreadyExDividend()
    {
        var expiry = Day.AddDays(35);
        var (price, _) = BarGreeks.Price(OptionRight.Put, 100, 95, 35 / 365.0, 0.04, 0.25);

        var result = BarGreeks.Solve(Bar(OptionRight.Put, 95m, expiry, Math.Round((decimal)price, 4), 100m), 0.04,
            [new ExDividend(Day, 5.00m)]);

        ((double)result.ImpliedVolatility!.Value).Should().BeApproximately(0.25, 0.0005);
    }

    [Theory]
    [InlineData(OptionRight.Put, 80, 15.00)] // below the put's intrinsic value of about 19.95
    [InlineData(OptionRight.Call, 100, 101.00)] // above the spot, which no call can be worth
    [InlineData(OptionRight.Put, 100, 99.00)] // would need a volatility past the solver's ceiling of 1,000%
    [InlineData(OptionRight.Put, 100, 0)] // a close of zero
    public void Solve_ShouldBeUnknown_WhenNoVolatilityGivesTheClose(OptionRight right, double spot, double close)
    {
        var result = BarGreeks.Solve(Bar(right, 100m, Day.AddDays(35), (decimal)close, (decimal)spot), 0.04, []);

        result.Should().Be(BarGreeks.Unknown);
        result.ImpliedVolatility.Should().BeNull();
        result.Delta.Should().BeNull();
    }

    [Fact]
    public void Solve_ShouldCountADividend_WhenItsExDateIsTheExpiryDay()
    {
        // Shares bought on expiry day trade without it, so an option held to expiry is priced without it too.
        var expiry = Day.AddDays(35);
        var spot = BarGreeks.EscrowedSpot(100, 0.04, [(35 / 365.0, 3.0)]);
        var (price, _) = BarGreeks.Price(OptionRight.Put, spot, 95, 35 / 365.0, 0.04, 0.25);

        var result = BarGreeks.Solve(Bar(OptionRight.Put, 95m, expiry, Math.Round((decimal)price, 4), 100m), 0.04,
            [new ExDividend(expiry, 3.00m), new ExDividend(expiry.AddDays(1), 50.00m)]);

        ((double)result.ImpliedVolatility!.Value).Should().BeApproximately(0.25, 0.0005);
    }

    // The maintainer's ruling of 2026-12-01: a put closing at exactly intrinsic keeps the IV and delta solved from it.
    // With a positive rate a European put's floor is the discounted strike less the spot, under intrinsic, so a
    // volatility prices it and the bar is solved like any other.
    [Fact]
    public void Solve_ShouldSolveThePut_WhenItClosesAtExactlyIntrinsic()
    {
        var result = BarGreeks.Solve(Bar(OptionRight.Put, 100m, Day.AddDays(30), 10.00m, 90m), 0.04, []);

        result.ImpliedVolatility.Should().NotBeNull().And.BePositive();
        result.Delta.Should().NotBeNull().And.BeLessThan(-0.5m);
    }

    [Fact]
    public void Solve_ShouldBeUnknown_WhenTheBarHadNoTrades()
    {
        var result = BarGreeks.Solve(Bar(OptionRight.Put, 95m, Day.AddDays(35), 1.20m, 100m) with { TradeCount = 0 }, 0.04, []);

        result.Should().Be(BarGreeks.Unknown);
    }

    [Fact]
    public void Solve_ShouldBeUnknown_WhenTheBarIsOnExpiryDay()
    {
        var result = BarGreeks.Solve(Bar(OptionRight.Put, 95m, Day, 0.05m, 100m), 0.04, []);

        result.Should().Be(BarGreeks.Unknown);
    }

    [Fact]
    public void Solve_ShouldBeUnknown_WhenTheDividendsExceedTheSpot()
    {
        var result = BarGreeks.Solve(Bar(OptionRight.Put, 5m, Day.AddDays(35), 0.50m, 3m), 0.04,
            [new ExDividend(Day.AddDays(10), 4.00m)]);

        result.Should().Be(BarGreeks.Unknown);
    }

    private static OptionDay Bar(OptionRight right, decimal strike, DateOnly expiry, decimal close, decimal underlyingClose) =>
        new(right, strike, expiry, Day, close, TradeCount: 12, underlyingClose);
}
