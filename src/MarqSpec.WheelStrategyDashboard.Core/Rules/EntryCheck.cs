namespace MarqSpec.WheelStrategyDashboard.Core.Rules;

/// <summary>The result of checking one option against the entry rules: every rule it failed, in rule order.</summary>
/// <param name="Failed">The rules the option failed; empty when it meets them all.</param>
public sealed record EntryCheck(IReadOnlyList<EntryRule> Failed)
{
    /// <summary>Whether the option meets every entry rule.</summary>
    public bool Passes => Failed.Count == 0;
}
