namespace MarqSpec.WheelStrategyDashboard.Core.Rules;

/// <summary>An open option's four cutoff levels, in <see cref="CutoffKind"/> order.</summary>
/// <param name="Levels">One level per cutoff.</param>
public sealed record CutoffStatus(IReadOnlyList<CutoffLevel> Levels)
{
    /// <summary>The cutoffs that have fired, in <see cref="CutoffKind"/> order.</summary>
    public IReadOnlyList<CutoffKind> Fired => [.. Levels.Where(level => level.Hit == true).Select(level => level.Kind)];

    /// <summary>The level of one cutoff.</summary>
    public CutoffLevel For(CutoffKind kind) => Levels.Single(level => level.Kind == kind);
}
