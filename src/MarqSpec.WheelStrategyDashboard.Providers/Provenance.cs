namespace MarqSpec.WheelStrategyDashboard.Providers;

/// <summary>
/// Where a returned value came from, how fresh it is and the time it describes (FR-17).
/// <see cref="AsOf"/> is always UTC (NFR-4).
/// </summary>
/// <param name="Source">The provider that produced the value: <c>alpaca</c> or <c>synthetic</c>.</param>
/// <param name="Freshness">The value's freshness label.</param>
/// <param name="AsOf">The time the value describes, in UTC.</param>
public sealed record Provenance(string Source, Freshness Freshness, DateTimeOffset AsOf)
{
    public string Source { get; } = string.IsNullOrWhiteSpace(Source)
        ? throw new ArgumentException("A provenance names its source.", nameof(Source))
        : Source;

    public DateTimeOffset AsOf { get; } = AsOf.Offset == TimeSpan.Zero
        ? AsOf
        : throw new ArgumentException("An as-of time is UTC (NFR-4).", nameof(AsOf));
}
