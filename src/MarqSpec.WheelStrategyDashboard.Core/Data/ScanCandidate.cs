namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>
/// One ticker's best put as a scan showed it, traded or not, with the inputs it was shown with (D-6, FR-3, FR-5).
/// Ratios are fractions: 0.1 is 10%.
/// </summary>
public sealed class ScanCandidate
{
    /// <summary>The candidate's key.</summary>
    public long Id { get; init; }

    /// <summary>The run that showed the candidate.</summary>
    public long ScanRunId { get; init; }

    /// <summary>The run that showed the candidate.</summary>
    public ScanRun? ScanRun { get; init; }

    /// <summary>The underlying's ticker.</summary>
    public required string Underlying { get; init; }

    /// <summary>The underlying's price when the candidate was shown.</summary>
    public decimal UnderlyingPrice { get; init; }

    /// <summary>The put's strike.</summary>
    public decimal Strike { get; init; }

    /// <summary>The put's expiration date.</summary>
    public DateOnly Expiry { get; init; }

    /// <summary>Days to expiry when the candidate was shown.</summary>
    public int Dte { get; init; }

    /// <summary>The put's delta, as the vendor gave it or as computed; null when neither had one (FR-17).</summary>
    public decimal? Delta { get; init; }

    /// <summary>The premium per share the candidate was priced at.</summary>
    public decimal PremiumPerShare { get; init; }

    /// <summary>The bid-ask spread as a percent of the mid (10 is 10%), as <c>WheelMath.SpreadPercent</c> computes it.</summary>
    public decimal SpreadPercent { get; init; }

    /// <summary>Open interest in the contract; null when the vendor gave none (FR-17).</summary>
    public int? OpenInterest { get; init; }

    /// <summary>The cash one contract secures: 100 × strike.</summary>
    public decimal Collateral { get; init; }

    /// <summary>Premium ÷ collateral × 365 ÷ DTE, as a fraction, when the candidate was shown.</summary>
    public decimal ProjectedAnnualizedReturn { get; init; }

    /// <summary>Whether the quote was live, delayed or simulated (FR-17).</summary>
    public DataFreshness Freshness { get; init; }

    /// <summary>The as-of time of the quote the candidate was priced from (UTC).</summary>
    public DateTimeOffset QuotedAt { get; init; }

    /// <summary>
    /// The underlying's last 90 daily closes when the candidate was shown, oldest first, as the JSON array
    /// <c>[{"date":"2026-11-30","close":112.4}]</c> (FR-7); empty when the provider gave none.
    /// </summary>
    public string ClosesJson { get; init; } = "[]";

    /// <summary>
    /// The put's liquidity by day when the candidate was shown, oldest first, as the JSON array
    /// <c>[{"date":"2026-11-30","volume":40,"openInterest":860,"spreadPercent":4.3}]</c> (FR-7). Volume comes from
    /// the contract's daily bars, open interest and spread from the scans that showed the same put; a value not
    /// known for a day is null.
    /// </summary>
    public string LiquidityJson { get; init; } = "[]";
}
