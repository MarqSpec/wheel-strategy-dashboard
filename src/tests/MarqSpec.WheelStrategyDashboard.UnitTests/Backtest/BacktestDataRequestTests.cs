using MarqSpec.WheelStrategyDashboard.Core.Backtest;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Backtest;

// The spread and the assumptions a run on cached data records (FR-13, FR-14).
public class BacktestDataRequestTests
{
    [Fact]
    public void SpreadOf_ShouldBeFivePercentOfMid_WhenTheSettingsAreTheDefaults()
    {
        new BacktestDataSettings().SpreadOf(2.40m).Should().Be(0.12m);
    }

    [Fact]
    public void Assumptions_ShouldNameTheSpreadTheRateAndTheWindow_WhenARunRecordsThem()
    {
        var assumptions = new BacktestDataSettings(RiskFreeRate: 0.045m, SpreadPercent: 7.5m).Assumptions(45);

        assumptions.Should().Contain("No historical option quotes: each bar's close is taken as mid, with a spread of 7.5% of mid applied.");
        assumptions.Should().Contain(a => a.Contains("at a 4.5% risk-free rate", StringComparison.Ordinal));
        assumptions.Should().Contain(a => a.StartsWith("Each contract is used from 45 days before expiry, from the first session its strike was within 30%", StringComparison.Ordinal));
        assumptions.Should().Contain(a => a.StartsWith("Today's session is not used", StringComparison.Ordinal));
    }
}
