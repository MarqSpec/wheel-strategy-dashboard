namespace MarqSpec.WheelStrategyDashboard.Core.Data;

// reference: REQUIREMENTS.md FR-12;
/// <summary>
/// The daily path of one put a scan showed, read once its expiry has passed: the underlying's close and the put's
/// own close each trading day from the first scan that showed it until a few weeks after expiry. The History
/// measures follow every scanned put forward from this path, so the provider is read once per put, never per request.
/// A read that comes back with no bars is stored empty and read again a day later, up to
/// <c>PutPathReader.MaxReads</c> reads in all.
/// </summary>
public sealed class PutPath
{
    /// <summary>The path's key.</summary>
    public long Id { get; init; }

    /// <summary>The underlying's ticker.</summary>
    public required string Underlying { get; init; }

    /// <summary>The put's strike.</summary>
    public decimal Strike { get; init; }

    /// <summary>The put's expiration date.</summary>
    public DateOnly Expiry { get; init; }

    /// <summary>The first New York date the path covers: the first scan that showed the put.</summary>
    public DateOnly FirstDate { get; set; }

    /// <summary>The last New York date the path covers.</summary>
    public DateOnly LastDate { get; set; }

    /// <summary>Whether the bars were live, delayed or simulated (FR-17); the least live of them.</summary>
    public DataFreshness Freshness { get; set; }

    /// <summary>When the path was last read (UTC).</summary>
    public DateTimeOffset ReadAt { get; set; }

    /// <summary>How many times it has been read: 1 for a path with days; more while the provider had no bars.</summary>
    public int Reads { get; set; }

    /// <summary>How many trading days <see cref="DaysJson"/> holds; 0 when the provider had no bars.</summary>
    public int DayCount { get; set; }

    /// <summary>
    /// Each trading day, oldest first, as the JSON array <c>[{"date":"2026-11-30","close":112.4,"optionClose":1.2}]</c>.
    /// A day the put did not trade has a null <c>optionClose</c>; empty when the provider had no bars.
    /// </summary>
    public string DaysJson { get; set; } = "[]";
}
