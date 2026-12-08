using System.ComponentModel.DataAnnotations;
using MarqSpec.WheelStrategyDashboard.Core.Backtest;

namespace MarqSpec.WheelStrategyDashboard.Api.Backtest;

// reference: REQUIREMENTS.md FR-13.2, D-21;
/// <summary>
/// When the backtest-cache purge runs, bound from the <c>Backtest</c> section beside
/// <see cref="BacktestDataOptions"/> (<c>Backtest__PurgeIntervalHours</c>). A value out of range stops the host at
/// start-up.
/// </summary>
public sealed class BacktestCacheJobOptions
{
    /// <summary>The <c>Backtest</c> section, shared with <see cref="BacktestDataOptions"/>.</summary>
    public const string SectionName = BacktestDataOptions.SectionName;

    /// <summary>Whether the daily purge runs. On by default, so the retention window is applied.</summary>
    public bool PurgeEnabled { get; set; } = true;

    /// <summary>Hours between passes. Default 24, once a day; 1 to 168.</summary>
    [Range(1, 168)]
    public int PurgeIntervalHours { get; set; } = 24;
}
