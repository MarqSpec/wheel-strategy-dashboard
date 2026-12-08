namespace MarqSpec.WheelStrategyDashboard.Core.Backtest;

// reference: REQUIREMENTS.md FR-13.2, D-21;
/// <summary>
/// Deletes cached backtest data dated before a cutoff and trims the coverage with it. A second call with the same
/// cutoff deletes nothing. <see cref="BacktestDataLoader"/> is the implementation.
/// </summary>
public interface IBacktestCachePurge
{
    /// <summary>
    /// Deletes cached bars, option bars and dividends dated before <paramref name="cutoff"/>, and trims each load so
    /// it no longer claims those dates. Returns how many tickers were visited.
    /// </summary>
    Task<int> PurgeOlderThanAsync(DateOnly cutoff, CancellationToken cancellationToken);
}
