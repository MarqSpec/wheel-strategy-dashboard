using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>A saved rule set chosen for new work, or why it cannot be.</summary>
/// <param name="RuleSet">The newest version of the set named; null when refused.</param>
/// <param name="Error">One sentence saying why it was refused; null when chosen.</param>
public sealed record RuleSetChoice(SavedRuleSet? RuleSet, string? Error);

/// <summary>How the stored rule-set versions are read (D-30).</summary>
public static class SavedRuleSetQueries
{
    /// <summary>The refusal of an id that names no version.</summary>
    public const string Unknown = "No saved rule set has that id.";

    /// <summary>The refusal of an archived rule set for new work.</summary>
    public const string Archived = "That rule set is archived; pick one that is not.";

    /// <summary>Each rule set's newest version: the one new work uses and the next edit follows.</summary>
    public static IQueryable<SavedRuleSet> Newest(this IQueryable<SavedRuleSet> versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        return versions.Where(r => !versions.Any(later => later.SetId == r.SetId && later.Version > r.Version));
    }

    /// <summary>
    /// The version new work (a cycle, a scan, a backtest) uses when it names <paramref name="ruleSetId"/>: the newest
    /// version of that id's rule set, so an id saved before an edit still picks the edited rules. Refused when no
    /// version has the id, and, unless <paramref name="allowArchived"/>, when the rule set is archived.
    /// </summary>
    public static async Task<RuleSetChoice> ForNewWorkAsync(
        this IQueryable<SavedRuleSet> versions, long ruleSetId, CancellationToken cancellationToken, bool allowArchived = false)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var setId = await versions.Where(r => r.Id == ruleSetId).Select(r => (long?)r.SetId).SingleOrDefaultAsync(cancellationToken);
        if (setId is null)
        {
            return new RuleSetChoice(null, Unknown);
        }

        var newest = await versions.Where(r => r.SetId == setId).OrderByDescending(r => r.Version).FirstAsync(cancellationToken);
        return newest.ArchivedAt is null || allowArchived ? new RuleSetChoice(newest, null) : new RuleSetChoice(null, Archived);
    }
}
