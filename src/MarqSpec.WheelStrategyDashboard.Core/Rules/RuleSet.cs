namespace MarqSpec.WheelStrategyDashboard.Core.Rules;

// reference: REQUIREMENTS.md FR-11 (D-11, one rule model);
/// <summary>
/// The one rule model (D-11): the entry rules a new option must meet and the four cutoffs an open one is measured
/// against. Positions, History and Backtest all read this type, so a backtest describes the rules actually traded.
/// Change a rule with <c>with</c>: <c>RuleSet.Default with { Cutoffs = RuleSet.Default.Cutoffs with { RollAtDaysToExpiry = 14 } }</c>.
/// </summary>
public sealed record RuleSet
{
    /// <summary>The PRD's defaults: 30–45 DTE, delta 0.20–0.30, open interest ≥ 100, spread ≤ 10%; profit-take at 50%, roll at 21 DTE or when the strike is tested, stop at 2× premium.</summary>
    public static RuleSet Default { get; } = new();

    /// <summary>The rules an option must meet to be sold.</summary>
    public EntryRules Entry { get; init; } = new();

    /// <summary>The exit levels an open option is measured against.</summary>
    public Cutoffs Cutoffs { get; init; } = new();

    /// <summary>Every way the rule set is inconsistent, as a sentence each; empty when it is valid.</summary>
    public IReadOnlyList<string> Validate() => [.. FieldErrors().Select(e => e.Message)];

    /// <summary>
    /// Every way the rule set is inconsistent, each keyed by the camelCase path of the field it is about
    /// (<c>entry.minDelta</c>, <c>cutoffs.stopLossMultiple</c>, or <c>entry</c> / <c>cutoffs</c> when one is missing);
    /// empty when it is valid.
    /// </summary>
    public IReadOnlyList<(string Field, string Message)> FieldErrors()
    {
        if (Entry is null || Cutoffs is null)
        {
            return [(Entry is null ? "entry" : "cutoffs", "A rule set needs both its entry rules and its cutoffs.")];
        }

        return
        [
            .. Entry.Errors().Select(e => ("entry." + e.Field, e.Message)),
            .. Cutoffs.Errors().Select(e => ("cutoffs." + e.Field, e.Message)),
        ];
    }
}
