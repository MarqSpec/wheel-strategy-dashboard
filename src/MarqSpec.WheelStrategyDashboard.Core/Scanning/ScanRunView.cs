using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Rules;

namespace MarqSpec.WheelStrategyDashboard.Core.Scanning;

/// <summary>One stored scan as the Scanner shows it (FR-3, FR-4, FR-7).</summary>
/// <param name="Id">The run's id.</param>
/// <param name="StartedAt">When it started, UTC.</param>
/// <param name="CompletedAt">When it stopped, UTC; null while it runs.</param>
/// <param name="Status">Running, complete, partial (it stopped short), cancelled or failed.</param>
/// <param name="Trigger">Scheduled or on demand.</param>
/// <param name="Filter">The <see cref="ScanFilter"/> document it ran with.</param>
/// <param name="RuleSetId">The saved rule set it used.</param>
/// <param name="RuleSetName">That rule set's name.</param>
/// <param name="EntryRules">The entry rules the puts were chosen under: the rule set's, with the filter's overrides.</param>
/// <param name="UniverseSize">Tickers the provider listed as optionable.</param>
/// <param name="TickersRead">Tickers read to the end, listed or not.</param>
/// <param name="StopReason">Why it stopped short or failed; null when it read every ticker.</param>
/// <param name="StartTicker">
/// Where it began: null at the top of the list, else the ticker where the run before it with the same filter stopped,
/// kept even when that ticker has since left the list.
/// </param>
/// <param name="Freshness">
/// The least live of the data read (FR-17), across every run in <paramref name="Slices"/>: live, delayed or simulated;
/// null before a quote was read.
/// </param>
/// <param name="QuotedAt">The oldest as-of time, UTC, of the data read at that freshness; null with it.</param>
/// <param name="Slices">
/// The runs its list is made of, newest first: this run, and, when it began where an earlier run with the same filter
/// stopped, that run and the ones before it, back to the run that began at the top of the alphabet or until they
/// come round to where the newest stopped (FR-4). One entry for a run read on its own.
/// </param>
/// <param name="Candidates">
/// The tickers listed, highest projected annualized return first; across <paramref name="Slices"/>, each ticker from
/// the newest run that read it.
/// </param>
public sealed record ScanRunView(
    long Id,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    RunStatus Status,
    ScanTrigger Trigger,
    ScanFilter Filter,
    long RuleSetId,
    string RuleSetName,
    EntryRules EntryRules,
    int UniverseSize,
    int TickersRead,
    string? StopReason,
    string? StartTicker,
    DataFreshness? Freshness,
    DateTimeOffset? QuotedAt,
    IReadOnlyList<ScanSliceView> Slices,
    IReadOnlyList<ScanCandidateView> Candidates);

/// <summary>One run's part of a list merged across runs (FR-4).</summary>
/// <param name="RunId">The run.</param>
/// <param name="StartedAt">When it started, UTC.</param>
/// <param name="Status">How it ended.</param>
/// <param name="StartTicker">Where it began: the ticker the run before it stopped at; null at the top of the list.</param>
/// <param name="NextTicker">The ticker it had not read when it stopped; null when it went through its whole list.</param>
/// <param name="TickersRead">Tickers it read to the end, listed or not.</param>
public sealed record ScanSliceView(
    long RunId,
    DateTimeOffset StartedAt,
    RunStatus Status,
    string? StartTicker,
    string? NextTicker,
    int TickersRead);

/// <summary>One ticker's best put, every input it was chosen on, and its sparkline series (FR-3, FR-7).</summary>
/// <param name="Id">The candidate's id, which a Wheel cycle links to (FR-10).</param>
/// <param name="RunId">The run that listed it.</param>
/// <param name="Underlying">The ticker.</param>
/// <param name="UnderlyingPrice">The share price it was shown at: the last trade, else the quote's mid.</param>
/// <param name="Strike">The put's strike.</param>
/// <param name="Expiry">The put's expiry.</param>
/// <param name="Dte">Days to expiry.</param>
/// <param name="Delta">The put's delta, negative, as the vendor gave it.</param>
/// <param name="PremiumPerShare">The mid of bid and ask.</param>
/// <param name="Collateral">100 × strike.</param>
/// <param name="ProjectedAnnualizedReturn">Premium × 100 ÷ collateral × 365 ÷ DTE, as a fraction.</param>
/// <param name="OpenInterest">Open interest; null when the vendor gave none.</param>
/// <param name="SpreadPercent">The bid-ask spread as a percentage of mid.</param>
/// <param name="Freshness">Live, delayed or simulated (FR-17).</param>
/// <param name="QuotedAt">The put quote's as-of time, UTC.</param>
/// <param name="Closes">The last 90 daily closes, oldest first.</param>
/// <param name="Liquidity">The put's volume, open interest and spread by day, oldest first.</param>
public sealed record ScanCandidateView(
    long Id,
    long RunId,
    string Underlying,
    decimal UnderlyingPrice,
    decimal Strike,
    DateOnly Expiry,
    int Dte,
    decimal? Delta,
    decimal PremiumPerShare,
    decimal Collateral,
    decimal ProjectedAnnualizedReturn,
    int? OpenInterest,
    decimal SpreadPercent,
    DataFreshness Freshness,
    DateTimeOffset QuotedAt,
    IReadOnlyList<ClosePoint> Closes,
    IReadOnlyList<LiquidityPoint> Liquidity);
