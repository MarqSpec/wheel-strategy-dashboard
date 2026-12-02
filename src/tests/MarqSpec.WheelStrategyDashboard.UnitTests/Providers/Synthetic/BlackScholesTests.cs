using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Providers.Synthetic;

// The synthetic chain's prices and deltas: S=100, K=100, T=1, r=5%, q=0, sigma=20% (Hull's textbook values).
public class BlackScholesTests
{
    [Theory]
    [InlineData(OptionRight.Call, 10.4506, 0.6368)]
    [InlineData(OptionRight.Put, 5.5735, -0.3632)]
    public void Price_ShouldMatchTheTextbookValue_WhenTheOptionIsAtTheMoney(OptionRight right, double price, double delta)
    {
        var result = BlackScholes.Price(right, spot: 100, strike: 100, years: 1, rate: 0.05, dividendYield: 0, volatility: 0.2);

        result.Price.Should().BeApproximately(price, 0.001);
        result.Delta.Should().BeApproximately(delta, 0.001);
    }

    [Fact]
    public void Price_ShouldReduceTheCallDeltaByTheDividendDiscount_WhenTheStockPaysADividend()
    {
        var result = BlackScholes.Price(OptionRight.Call, spot: 100, strike: 100, years: 1, rate: 0.05, dividendYield: 0.03,
            volatility: 0.2);

        // e^(-qT) N(d1) with d1 = (0.05 - 0.03 + 0.02) / 0.2 = 0.2.
        result.Delta.Should().BeApproximately(Math.Exp(-0.03) * 0.5793, 0.001);
    }

    [Theory]
    [InlineData(OptionRight.Put, 90, 10, -1)]
    [InlineData(OptionRight.Put, 110, 0, 0)]
    [InlineData(OptionRight.Call, 110, 10, 1)]
    [InlineData(OptionRight.Call, 90, 0, 0)]
    public void Price_ShouldBeIntrinsic_WhenTheOptionExpiresToday(OptionRight right, double spot, double price, double delta)
    {
        var result = BlackScholes.Price(right, spot, strike: 100, years: 0, rate: 0.05, dividendYield: 0, volatility: 0.2);

        result.Price.Should().BeApproximately(price, 1e-9);
        result.Delta.Should().Be(delta);
    }
}
