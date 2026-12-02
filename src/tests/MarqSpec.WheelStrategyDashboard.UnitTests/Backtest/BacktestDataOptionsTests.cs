using System.ComponentModel.DataAnnotations;
using MarqSpec.WheelStrategyDashboard.Core.Backtest;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Backtest;

// reference: REQUIREMENTS.md FR-13;
public sealed class BacktestDataOptionsTests
{
    [Fact]
    public void ToSettings_ShouldBeFourPercentFivePercentAndThirty_WhenNothingIsConfigured()
    {
        new BacktestDataOptions().ToSettings().Should().Be(new BacktestDataSettings(0.04m, 5m, 30m));
    }

    [Fact]
    public void Validate_ShouldAccept_WhenEverySettingIsAtItsBounds()
    {
        Errors(new BacktestDataOptions { RiskFreeRate = 0m, SpreadPercent = 50m, StrikeBandPercent = 5m }).Should().BeEmpty();
    }

    [Theory]
    [InlineData(-0.01, 5, 30, nameof(BacktestDataOptions.RiskFreeRate))]
    [InlineData(0.21, 5, 30, nameof(BacktestDataOptions.RiskFreeRate))]
    [InlineData(0.04, -1, 30, nameof(BacktestDataOptions.SpreadPercent))]
    [InlineData(0.04, 51, 30, nameof(BacktestDataOptions.SpreadPercent))]
    [InlineData(0.04, 5, 4, nameof(BacktestDataOptions.StrikeBandPercent))]
    [InlineData(0.04, 5, 101, nameof(BacktestDataOptions.StrikeBandPercent))]
    public void Validate_ShouldRefuseTheSetting_WhenItIsOutOfRange(double rate, double spread, double band, string member)
    {
        var errors = Errors(new BacktestDataOptions
        {
            RiskFreeRate = (decimal)rate,
            SpreadPercent = (decimal)spread,
            StrikeBandPercent = (decimal)band,
        });

        errors.Should().ContainSingle().Which.MemberNames.Should().Equal(member);
    }

    private static List<ValidationResult> Errors(BacktestDataOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);
        return results;
    }
}
