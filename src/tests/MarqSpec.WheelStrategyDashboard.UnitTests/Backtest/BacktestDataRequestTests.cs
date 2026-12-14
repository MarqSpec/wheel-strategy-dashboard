using System.Text.Json;
using MarqSpec.WheelStrategyDashboard.Api.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Providers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Backtest;

// The spread and the assumptions a run on cached data records (FR-13.6, FR-14.6).
public class BacktestDataRequestTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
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
        assumptions.Should().Contain("Bars are cached for the synthetic feed; a different feed is loaded on its own.");
    }

    [Fact]
    public void RetentionCutoff_ShouldKeepTheSessionExactlyThreeYearsAgo_WhenTheWindowIsTheDefault()
    {
        var today = new DateOnly(2026, 7, 1);

        new BacktestDataOptions().RetentionYears.Should().Be(3);
        new BacktestDataOptions().RetentionCutoff(today).Should().Be(new DateOnly(2023, 7, 1));
        new BacktestDataOptions { RetentionYears = 2 }.RetentionCutoff(today).Should().Be(new DateOnly(2024, 7, 1));
    }

    // The default keeps the longest range one run may cover, so a run's first session is not purged under it.
    [Fact]
    public void RetentionCutoff_ShouldCoverALongestRun_WhenTheWindowIsTheDefault()
    {
        var today = new DateOnly(2026, 7, 1);

        new BacktestDataOptions().RetentionCutoff(today).Should().BeOnOrBefore(today.AddDays(-(BacktestService.MaxDays - 1)));
    }

    [Fact]
    public void RetentionCutoff_ShouldFallOnTheTwentyEighth_WhenTodayIsTheTwentyNinthOfFebruary()
    {
        new BacktestDataOptions().RetentionCutoff(new DateOnly(2028, 2, 29)).Should().Be(new DateOnly(2025, 2, 28));
    }

    [Fact]
    public void Feed_ShouldStayTheDefault_WhenAStoredRunHasNoFeed()
    {
        var settings = JsonSerializer.Deserialize<BacktestDataSettings>(
            """{"riskFreeRate":0.04,"spreadPercent":5,"strikeBandPercent":30}""", Json);

        settings!.Feed.Should().Be(BacktestFeeds.Synthetic);
        new BacktestDataOptions().ToSettings(BacktestFeeds.Synthetic).Feed.Should().Be(BacktestFeeds.Synthetic);
        BacktestFeeds.Alpaca("delayed_sip", "indicative").Should().Be("alpaca:sip/indicative");
    }

    [Fact]
    public void AddBacktestApi_ShouldUseTheSyntheticKey_WhenNoAlpacaKeyIsConfigured()
    {
        FeedFor().Should().Be(BacktestFeeds.Synthetic);
    }

    [Fact]
    public void AddBacktestApi_ShouldUseTheAlpacaKey_WhenAlpacaCredentialsAreConfigured()
    {
        FeedFor(("Alpaca:KeyId", SyntheticKeys.AlpacaKeyId("KEYID0007")),
            ("Alpaca:SecretKey", SyntheticKeys.AlpacaSecret("never-real-0007")),
            ("Alpaca:StockFeed", "delayed_sip"), ("Alpaca:OptionFeed", "opra")).Should().Be("alpaca:sip/opra");
    }

    private static string FeedFor(params (string Key, string Value)[] values)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(value => new KeyValuePair<string, string?>(value.Key, value.Value)))
            .Build();
        var services = new ServiceCollection();
        services.AddMarketData(configuration);
        services.AddBacktestApi(configuration);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<BacktestDataSettings>().Feed;
    }
}
