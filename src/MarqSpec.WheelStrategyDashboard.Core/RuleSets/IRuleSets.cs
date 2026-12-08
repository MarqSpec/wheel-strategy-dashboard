using MarqSpec.WheelStrategyDashboard.Core.Positions;

namespace MarqSpec.WheelStrategyDashboard.Core.RuleSets;

// reference: REQUIREMENTS.md FR-11, FR-26;
/// <summary>
/// The saved rule sets and their versions (D-30). An edit saves the next version and never changes one already
/// saved, so a scan, cycle or backtest keeps the rules it was measured with; a rule set is archived, never deleted.
/// Refusals are <see cref="RuleSetException"/>s.
/// </summary>
public interface IRuleSets
{
    /// <summary>Each rule set's newest version, by name; archived ones only when <paramref name="includeArchived"/>.</summary>
    Task<IReadOnlyList<RuleSetView>> ListAsync(bool includeArchived, CancellationToken cancellationToken);

    /// <summary>Every version of the rule set <paramref name="ruleSetId"/> is a version of, oldest first.</summary>
    Task<IReadOnlyList<RuleSetView>> ListVersionsAsync(long ruleSetId, CancellationToken cancellationToken);

    /// <summary>Saves a new rule set as its version 1.</summary>
    Task<RuleSetView> CreateAsync(RuleSetInput input, CancellationToken cancellationToken);

    /// <summary>
    /// Saves the next version of the rule set whose newest version is <paramref name="ruleSetId"/>, with a new name,
    /// new rules or both; nothing is saved when neither changes.
    /// </summary>
    Task<RuleSetView> EditAsync(long ruleSetId, RuleSetInput input, CancellationToken cancellationToken);

    /// <summary>
    /// Archives the rule set whose newest version is <paramref name="ruleSetId"/>: no new cycle, scan or backtest can
    /// pick it, and what already uses it keeps working. Archiving an archived rule set changes nothing.
    /// </summary>
    Task<RuleSetView> ArchiveAsync(long ruleSetId, CancellationToken cancellationToken);
}
