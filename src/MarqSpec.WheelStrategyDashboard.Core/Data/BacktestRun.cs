namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>One backtest, with everything needed to reproduce it (FR-14.5, FR-14.6).</summary>
public sealed class BacktestRun
{
    /// <summary>The run's key.</summary>
    public long Id { get; init; }

    /// <summary>When the run started (UTC).</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>When the run stopped (UTC); null while it is running.</summary>
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>Whether the run is going, finished, cancelled or failed.</summary>
    public RunStatus Status { get; set; }

    /// <summary>The rule set the run simulated.</summary>
    public long SavedRuleSetId { get; init; }

    /// <summary>The rule set the run simulated.</summary>
    public SavedRuleSet? SavedRuleSet { get; init; }

    /// <summary>The tickers the run simulated.</summary>
    public required List<string> Tickers { get; init; }

    /// <summary>The first day of the requested range.</summary>
    public DateOnly FromDate { get; init; }

    /// <summary>The last day of the requested range.</summary>
    public DateOnly ToDate { get; init; }

    /// <summary>The cash budget the run started with.</summary>
    public decimal StartingCash { get; init; }

    /// <summary>The fill-model settings the run used, as a JSON document.</summary>
    public required string FillModelJson { get; init; }

    /// <summary>The first day of market data the run actually had; null until it has read any.</summary>
    public DateOnly? DataFromDate { get; set; }

    /// <summary>The last day of market data the run actually had; null until it has read any.</summary>
    public DateOnly? DataToDate { get; set; }

    /// <summary>Every assumption the run applied, as a JSON document (FR-14.6).</summary>
    public required string AssumptionsJson { get; set; }

    /// <summary>The rule set's entry rules and cutoffs as they stood when the run started, as a JSON document: the run stays reproducible after the saved rule set changes.</summary>
    public required string RulesJson { get; init; }

    /// <summary>The market-data settings the run's bars were priced with (risk-free rate, spread, strike band), as a JSON document.</summary>
    public required string DataSettingsJson { get; init; }

    /// <summary>The least live of the data the run read (FR-17); null until it has read any.</summary>
    public DataFreshness? Freshness { get; set; }

    /// <summary>Why the run was cancelled or failed, as one sentence; null when it completed.</summary>
    public string? StopReason { get; set; }

    /// <summary>The account's value at the last session's close; null until the run completes.</summary>
    public decimal? EndingEquity { get; set; }

    /// <summary>Ending equity over starting cash, less one, as a fraction; null until the run completes.</summary>
    public decimal? TotalReturn { get; set; }

    /// <summary>The total return compounded to a 365-day year, as a fraction; null until the run completes, or when the data spans under a day.</summary>
    public decimal? AnnualizedReturn { get; set; }

    /// <summary>The largest fall in equity from a peak, as a fraction of that peak; null until the run completes.</summary>
    public decimal? MaxDrawdown { get; set; }

    /// <summary>How many puts were assigned; null until the run completes.</summary>
    public int? AssignmentCount { get; set; }

    /// <summary>How many covered calls were assigned, selling the shares; null until the run completes.</summary>
    public int? CalledAwayCount { get; set; }

    /// <summary>How many cycles closed before the run ended: the realized returns' sample size; null until the run completes.</summary>
    public int? ClosedCycleCount { get; set; }

    /// <summary>How many sessions the run covered: the equity curve's sample size; null until the run completes.</summary>
    public int? TradingDays { get; set; }

    /// <summary>The equity curve, one point per session, as a JSON document; null until the run completes.</summary>
    public string? EquityJson { get; set; }

    /// <summary>The simulated cycles the run produced.</summary>
    public ICollection<BacktestCycle> Cycles { get; init; } = [];
}
