namespace MarqSpec.WheelStrategyDashboard.Core.Rules;

/// <summary>Where one cutoff sits for an open option, and whether it has been hit.</summary>
/// <param name="Kind">Which cutoff this is; it says what unit <paramref name="Level"/> is in.</param>
/// <param name="Level">The value at which it fires; null when it does not apply, such as a profit-take on zero premium.</param>
/// <param name="Hit">True when it has fired, false when not, null when the price it needs is unknown or it does not apply.</param>
public sealed record CutoffLevel(CutoffKind Kind, decimal? Level, bool? Hit);
