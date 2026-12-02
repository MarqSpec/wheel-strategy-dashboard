using MarqSpec.WheelStrategyDashboard.Core.Rules;

namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>
/// One named rule set as it is stored (FR-11, D-11). Its rules are the domain <see cref="RuleSet"/> itself, so
/// Positions, History and Backtest read back exactly the type they evaluate.
/// </summary>
public sealed class SavedRuleSet
{
    /// <summary>The saved rule set's key.</summary>
    public long Id { get; init; }

    /// <summary>The name the user gives the rule set; unique.</summary>
    public required string Name { get; set; }

    /// <summary>The entry rules and the four cutoffs.</summary>
    public required RuleSet Rules { get; set; }

    /// <summary>When the rule set was saved (UTC).</summary>
    public DateTimeOffset CreatedAt { get; init; }
}
