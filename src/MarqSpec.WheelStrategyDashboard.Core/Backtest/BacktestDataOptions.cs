using System.ComponentModel.DataAnnotations;

namespace MarqSpec.WheelStrategyDashboard.Core.Backtest;

// reference: REQUIREMENTS.md FR-13, D-10;
/// <summary>
/// The backtest's market-data settings, bound from the <c>Backtest</c> section (<c>Backtest__RiskFreeRate</c> and so
/// on). A value out of range stops the host at start-up. A run takes them as <see cref="BacktestDataSettings"/>.
/// </summary>
public sealed class BacktestDataOptions
{
    public const string SectionName = "Backtest";

    /// <summary>The continuous annual risk-free rate the IVs are solved at, as a fraction. Default 0.04 (4%); 0 to 0.2.</summary>
    [Range(typeof(decimal), "0", "0.2")]
    public decimal RiskFreeRate { get; set; } = 0.04m;

    /// <summary>The bid-ask spread applied around each bar's close, in percent of the close. Default 5; 0 to 50.</summary>
    [Range(typeof(decimal), "0", "50")]
    public decimal SpreadPercent { get; set; } = 5m;

    /// <summary>How far from the underlying's close a strike may be, at some session in its contract's days, for the contract to be loaded, in percent. Default 30; 5 to 100.</summary>
    [Range(typeof(decimal), "5", "100")]
    public decimal StrikeBandPercent { get; set; } = 30m;

    /// <summary>
    /// How many years of cached bars, option bars and dividends are kept. Default 3, the longest range one backtest
    /// may cover (<see cref="BacktestService.MaxDays"/>), so a run's early sessions are not purged and fetched again.
    /// A session dated before today's New York date minus this many years is purged. 1 to 10.
    /// </summary>
    [Range(1, 10)]
    public int RetentionYears { get; set; } = 3;

    /// <summary>The first session that is still kept when <paramref name="today"/> is the New York date.</summary>
    public DateOnly RetentionCutoff(DateOnly today) => today.AddYears(-RetentionYears);

    /// <summary>The settings a run is loaded and priced with. A blank <paramref name="feed"/> is <see cref="BacktestFeeds.Synthetic"/>.</summary>
    public BacktestDataSettings ToSettings(string? feed = null) =>
        new(RiskFreeRate, SpreadPercent, StrikeBandPercent, string.IsNullOrWhiteSpace(feed) ? BacktestFeeds.Synthetic : feed);
}
