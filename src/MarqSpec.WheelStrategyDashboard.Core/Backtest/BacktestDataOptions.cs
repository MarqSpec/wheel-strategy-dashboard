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

    /// <summary>The settings a run is loaded and priced with.</summary>
    public BacktestDataSettings ToSettings() => new(RiskFreeRate, SpreadPercent, StrikeBandPercent);
}
