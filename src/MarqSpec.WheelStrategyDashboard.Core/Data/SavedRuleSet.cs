using MarqSpec.WheelStrategyDashboard.Core.Rules;

namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>
/// One version of a named rule set as it is stored (FR-11, D-11). Its rules are the domain <see cref="RuleSet"/>
/// itself, so Positions, History and Backtest read back exactly the type they evaluate. A row's name and rules never
/// change once saved: an edit saves the next version, and every scan, cycle and backtest keeps pointing at the
/// version it used (D-30).
/// </summary>
public sealed class SavedRuleSet
{
    /// <summary>This version's key: what a scan run, a Wheel cycle and a backtest run name.</summary>
    public long Id { get; init; }

    /// <summary>The rule set this row is a version of; every version of one rule set shares it (D-30).</summary>
    public long SetId { get; init; }

    /// <summary>Which version of its rule set this row is, from 1; an edit saves the next one (D-30).</summary>
    public int Version { get; init; } = 1;

    /// <summary>The name the user gave this version; unique among the rule sets' newest versions.</summary>
    public required string Name { get; init; }

    /// <summary>The entry rules and the four cutoffs.</summary>
    public required RuleSet Rules { get; init; }

    /// <summary>When this version was saved (UTC).</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// When the user archived the rule set (UTC), held on its newest version; null while it can be picked for new
    /// work. An archived rule set is never deleted, and what already uses it keeps working (D-30).
    /// </summary>
    public DateTimeOffset? ArchivedAt { get; set; }
}
