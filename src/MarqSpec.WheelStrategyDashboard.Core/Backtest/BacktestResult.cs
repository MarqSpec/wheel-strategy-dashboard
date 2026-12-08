using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.Backtest;

// reference: REQUIREMENTS.md FR-14, FR-15, FR-20;
/// <summary>What one backtest came to. Ratios are fractions: 0.1 is 10%. Every statistic comes with its sample size.</summary>
/// <param name="Cycles">Every simulated cycle, in the order they opened.</param>
/// <param name="Equity">The account's value at each session's close.</param>
/// <param name="EndingEquity">The account's value at the last session's close; the starting cash when there was none.</param>
/// <param name="TotalReturn">Ending equity over starting cash, less one.</param>
/// <param name="AnnualizedReturn">The total return compounded to a 365-day year; null when the data spans under a day or the account was wiped out.</param>
/// <param name="MaxDrawdown">The largest fall from a peak, the starting cash included, as a fraction of that peak.</param>
/// <param name="AssignmentCount">How many puts were assigned.</param>
/// <param name="CalledAwayCount">How many covered calls were assigned, selling the shares.</param>
/// <param name="ClosedCycleCount">How many cycles closed before the run ended: the sample the realized returns are over.</param>
/// <param name="TradingDays">How many sessions the run covered: the equity curve's sample size.</param>
/// <param name="DataFrom">The first session with data; null when there was none.</param>
/// <param name="DataTo">The last session with data; null when there was none.</param>
/// <param name="Assumptions">Every assumption the simulation applied, in plain words (FR-14.6).</param>
public sealed record BacktestResult(
    IReadOnlyList<SimulatedCycle> Cycles,
    IReadOnlyList<EquityPoint> Equity,
    decimal EndingEquity,
    decimal TotalReturn,
    decimal? AnnualizedReturn,
    decimal MaxDrawdown,
    int AssignmentCount,
    int CalledAwayCount,
    int ClosedCycleCount,
    int TradingDays,
    DateOnly? DataFrom,
    DateOnly? DataTo,
    IReadOnlyList<string> Assumptions);

/// <summary>The account's value at one session's close: cash, plus shares at the close, less open options at their last close.</summary>
public sealed record EquityPoint(DateOnly Date, decimal Equity);

/// <summary>One simulated Wheel cycle: a put sold, through any assignment and calls, until it closes or the run ends.</summary>
/// <param name="Underlying">The ticker.</param>
/// <param name="OpenedOn">The session the first put was sold.</param>
/// <param name="ClosedOn">The session it closed; null when it was still open at the end of the run.</param>
/// <param name="Collateral">The most cash the cycle's puts secured at once: 100 × strike.</param>
/// <param name="NetPremium">Every premium received less every buy-back and commission, in dollars.</param>
/// <param name="Dividends">The dividends credited on the cycle's shares, in dollars.</param>
/// <param name="RealizedPnl">Net premium, dividends and the shares' gain or loss, in dollars; null while the cycle is open.</param>
/// <param name="RealizedReturn">The realized P&amp;L over the collateral; null while the cycle is open.</param>
/// <param name="Legs">The cycle's trades, in order.</param>
public sealed record SimulatedCycle(
    string Underlying,
    DateOnly OpenedOn,
    DateOnly? ClosedOn,
    decimal Collateral,
    decimal NetPremium,
    decimal Dividends,
    decimal? RealizedPnl,
    decimal? RealizedReturn,
    IReadOnlyList<SimulatedLeg> Legs);

/// <summary>One simulated trade of a cycle. Prices are per share; one contract each.</summary>
/// <param name="Date">The session it happened at the close of.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Right">The option's right.</param>
/// <param name="Strike">The option's strike; after a roll, the new option's.</param>
/// <param name="Expiry">The option's expiry; after a roll, the new option's.</param>
/// <param name="Contracts">The contracts traded.</param>
/// <param name="PricePerShare">The fill: a sale's price or a buy-back's; 0 for an expiry, assignment or called away.</param>
/// <param name="Fees">The commission paid, in dollars.</param>
/// <param name="UnderlyingClose">The underlying's close that session.</param>
/// <param name="Reason">The cutoff that fired, for a buy-back or roll; null otherwise.</param>
/// <param name="BuyBackPerShare">For a roll, what the old option was bought back at.</param>
/// <param name="RolledFromStrike">For a roll, the old option's strike.</param>
/// <param name="RolledFromExpiry">For a roll, the old option's expiry.</param>
public sealed record SimulatedLeg(
    DateOnly Date,
    LegKind Kind,
    OptionRight Right,
    decimal Strike,
    DateOnly Expiry,
    int Contracts,
    decimal PricePerShare,
    decimal Fees,
    decimal UnderlyingClose,
    CutoffKind? Reason = null,
    decimal? BuyBackPerShare = null,
    decimal? RolledFromStrike = null,
    DateOnly? RolledFromExpiry = null);
