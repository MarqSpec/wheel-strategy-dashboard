using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Rules;

namespace MarqSpec.WheelStrategyDashboard.Core.Backtest;

// reference: REQUIREMENTS.md FR-14, FR-15, FR-17, FR-20;

/// <summary>A request to run a backtest. A value left out takes its default; every one is checked before the run starts.</summary>
/// <param name="Tickers">The underlyings, 1 to <see cref="BacktestService.MaxTickers"/>.</param>
/// <param name="From">The first day of the range.</param>
/// <param name="To">The last day of the range, no later than today.</param>
/// <param name="StartingCash">The cash budget, in dollars.</param>
/// <param name="RuleSetId">The saved rule set to simulate; the default rule set when null.</param>
/// <param name="SpreadFraction">The share of the spread a fill gives up (D-12); 0.25 when null.</param>
/// <param name="CommissionPerContract">The commission on each contract sold or bought back; 0 when null.</param>
public sealed record BacktestRequest(
    IReadOnlyList<string>? Tickers,
    DateOnly? From,
    DateOnly? To,
    decimal? StartingCash,
    long? RuleSetId = null,
    decimal? SpreadFraction = null,
    decimal? CommissionPerContract = null)
{
    /// <summary>The fill model the request asks for, defaults filled in.</summary>
    public FillModel ToFillModel() => new(SpreadFraction ?? FillModel.Default.SpreadFraction,
        CommissionPerContract ?? FillModel.Default.CommissionPerContract);
}

/// <summary>Which part of a run is going.</summary>
public enum BacktestStep
{
    /// <summary>Loading the tickers' history, or reading it from the cache (FR-13.1).</summary>
    Loading,

    /// <summary>Replaying the Wheel over it.</summary>
    Simulating,
}

/// <summary>How far a running backtest has got.</summary>
/// <param name="Step">Loading the data or simulating.</param>
/// <param name="Done">Tickers loaded so far; while simulating, every ticker.</param>
/// <param name="Total">Tickers in the run.</param>
public sealed record BacktestProgress(BacktestStep Step, int Done, int Total);

/// <summary>A completed run's statistics, each with its sample size (FR-15, FR-20). Ratios are fractions: 0.1 is 10%.</summary>
/// <param name="EndingEquity">The account's value at the last session's close.</param>
/// <param name="TotalReturn">Ending equity over starting cash, less one.</param>
/// <param name="AnnualizedReturn">The total return compounded to a 365-day year; null when the data spans under a day.</param>
/// <param name="MaxDrawdown">The largest fall from a peak, as a fraction of that peak.</param>
/// <param name="AssignmentCount">Puts assigned.</param>
/// <param name="CalledAwayCount">Covered calls assigned.</param>
/// <param name="CycleCount">Cycles opened.</param>
/// <param name="ClosedCycleCount">Cycles closed before the run ended: the realized returns' sample size.</param>
/// <param name="TradingDays">Sessions covered: the equity curve's, the return's and the drawdown's sample size.</param>
public sealed record BacktestStatistics(
    decimal EndingEquity,
    decimal TotalReturn,
    decimal? AnnualizedReturn,
    decimal MaxDrawdown,
    int AssignmentCount,
    int CalledAwayCount,
    int CycleCount,
    int ClosedCycleCount,
    int TradingDays);

/// <summary>One stored run as the run list shows it, newest first.</summary>
/// <param name="Id">The run's id.</param>
/// <param name="StartedAt">When it started, UTC.</param>
/// <param name="CompletedAt">When it stopped, UTC; null while it runs.</param>
/// <param name="Status">Running, complete, cancelled or failed.</param>
/// <param name="StopReason">Why it was cancelled or failed; null otherwise.</param>
/// <param name="RuleSetId">The saved rule set it simulated.</param>
/// <param name="RuleSetName">That rule set's name.</param>
/// <param name="Tickers">The underlyings.</param>
/// <param name="From">The first day of the range asked for.</param>
/// <param name="To">The last day of the range asked for.</param>
/// <param name="StartingCash">The cash budget.</param>
/// <param name="Freshness">The least live of the data read (FR-17); null before any was read.</param>
/// <param name="Statistics">The results; null until it completes.</param>
public sealed record BacktestRunSummary(
    long Id,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    RunStatus Status,
    string? StopReason,
    long RuleSetId,
    string RuleSetName,
    IReadOnlyList<string> Tickers,
    DateOnly From,
    DateOnly To,
    decimal StartingCash,
    DataFreshness? Freshness,
    BacktestStatistics? Statistics);

/// <summary>One simulated cycle as stored.</summary>
/// <param name="Underlying">The ticker.</param>
/// <param name="OpenedOn">The session its first put was sold.</param>
/// <param name="ClosedOn">The session it closed; null when it was open at the end of the run.</param>
/// <param name="Collateral">The most cash its puts secured at once.</param>
/// <param name="NetPremium">Premium received less buy-backs and commissions.</param>
/// <param name="Dividends">Dividends credited on its shares.</param>
/// <param name="RealizedPnl">Net premium, dividends and the shares' gain or loss; null while open.</param>
/// <param name="RealizedReturn">The realized P&amp;L over the collateral; null while open.</param>
/// <param name="Legs">Its trades, in order.</param>
public sealed record BacktestCycleView(
    string Underlying,
    DateOnly OpenedOn,
    DateOnly? ClosedOn,
    decimal Collateral,
    decimal NetPremium,
    decimal Dividends,
    decimal? RealizedPnl,
    decimal? RealizedReturn,
    IReadOnlyList<SimulatedLeg> Legs);

/// <summary>One stored run with everything it was run on and everything it came to (FR-14, FR-15).</summary>
/// <param name="Summary">The run as the list shows it.</param>
/// <param name="Rules">The entry rules and cutoffs simulated, as they stood when it started.</param>
/// <param name="Fill">The fill model (D-12).</param>
/// <param name="Data">The settings its bars were priced with (D-10).</param>
/// <param name="DataFrom">The first session it had data for; null until it has read any.</param>
/// <param name="DataTo">The last session it had data for; null until it has read any.</param>
/// <param name="Assumptions">Every assumption it applied, data and simulation alike.</param>
/// <param name="ThinBelow">A sample under this many is thin, and is shown flagged (FR-20).</param>
/// <param name="Progress">How far it has got while it runs; null once it has stopped.</param>
/// <param name="Cycles">Every simulated cycle, in the order they opened; empty until it completes.</param>
/// <param name="Equity">The equity curve, one point per session; empty until it completes.</param>
public sealed record BacktestRunView(
    BacktestRunSummary Summary,
    RuleSet Rules,
    FillModel Fill,
    BacktestDataSettings Data,
    DateOnly? DataFrom,
    DateOnly? DataTo,
    IReadOnlyList<string> Assumptions,
    int ThinBelow,
    BacktestProgress? Progress,
    IReadOnlyList<BacktestCycleView> Cycles,
    IReadOnlyList<EquityPoint> Equity);
