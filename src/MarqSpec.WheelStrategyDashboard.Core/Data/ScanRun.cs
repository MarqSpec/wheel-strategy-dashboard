namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>One run of the scan job, scheduled or on demand, with every candidate it showed (FR-4, FR-5).</summary>
public sealed class ScanRun
{
    /// <summary>The run's key.</summary>
    public long Id { get; init; }

    /// <summary>When the run started (UTC); retention counts from here.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>When the run stopped (UTC); null while it is running.</summary>
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>Whether the run is going, finished, or stopped short and is shown as partial.</summary>
    public RunStatus Status { get; set; }

    /// <summary>What started the run.</summary>
    public ScanTrigger Trigger { get; init; }

    /// <summary>The cash budget the candidates were fitted to.</summary>
    public decimal CashBudget { get; init; }

    /// <summary>The <c>ScanFilter</c> document the run used, exactly as given (FR-6, D-7).</summary>
    public required string FilterJson { get; init; }

    /// <summary>The rule set whose entry rules chose the candidates.</summary>
    public long SavedRuleSetId { get; init; }

    /// <summary>The rule set whose entry rules chose the candidates.</summary>
    public SavedRuleSet? SavedRuleSet { get; init; }

    /// <summary>How many tickers the provider listed as optionable when the run started; 0 until it has read them.</summary>
    public int UniverseSize { get; set; }

    /// <summary>
    /// How many of those tickers the run read to the end, listed or not. Fewer than <see cref="UniverseSize"/> makes
    /// the run <see cref="RunStatus.Partial"/> (FR-4).
    /// </summary>
    public int TickersRead { get; set; }

    /// <summary>Why the run stopped short or failed, as one sentence; null when it read every ticker.</summary>
    public string? StopReason { get; set; }

    /// <summary>
    /// Where the run began: null when it began at the top of the list (A to Z), else where the run before it with the
    /// same filter stopped short, the first ticker that run had not read (FR-4). The run read from the first ticker
    /// not before it, so it is kept even when that ticker has since left the list.
    /// </summary>
    public string? StartTicker { get; set; }

    /// <summary>
    /// The ticker the run had not read yet when it stopped: where the next run with the same filter begins. Null once
    /// the run has been through its whole list, and before it has read the list.
    /// </summary>
    public string? NextTicker { get; set; }

    /// <summary>
    /// The least live of the market data the run read: live, delayed or simulated; null before it read a quote. A
    /// run that lists nothing still shows it, so the Scanner can say the result was not live (FR-17).
    /// </summary>
    public DataFreshness? Freshness { get; set; }

    /// <summary>The oldest as-of time, UTC, of the data read at <see cref="Freshness"/>; null with it.</summary>
    public DateTimeOffset? QuotedAt { get; set; }

    /// <summary>Every candidate the run showed, traded or not (D-6).</summary>
    public ICollection<ScanCandidate> Candidates { get; init; } = [];
}
