using MarqSpec.WheelStrategyDashboard.Providers;

namespace MarqSpec.WheelStrategyDashboard.Core.Scanning;

// reference: REQUIREMENTS.md FR-4 (D-5);
/// <summary>The order a scan reads the universe in: A to Z, begun at a resume point and wrapped round to the top.</summary>
public static class ScanOrder
{
    /// <summary>
    /// The universe sorted by ticker (ordinal), each ticker once. With <paramref name="resumeAt"/>, it begins at the
    /// first ticker not before it and wraps round, so every ticker is still read once; a resume point past the last
    /// ticker begins at the top.
    /// </summary>
    public static IReadOnlyList<OptionableAsset> Of(IReadOnlyList<OptionableAsset> universe, string? resumeAt)
    {
        ArgumentNullException.ThrowIfNull(universe);
        var sorted = universe
            .DistinctBy(a => a.Ticker.Value, StringComparer.Ordinal)
            .OrderBy(a => a.Ticker.Value, StringComparer.Ordinal)
            .ToList();
        if (resumeAt is null)
        {
            return sorted;
        }

        var start = sorted.FindIndex(a => string.CompareOrdinal(a.Ticker.Value, resumeAt) >= 0);
        return start <= 0 ? sorted : [.. sorted[start..], .. sorted[..start]];
    }
}
