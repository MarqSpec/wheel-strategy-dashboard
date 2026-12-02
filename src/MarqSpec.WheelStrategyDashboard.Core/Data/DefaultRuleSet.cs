using MarqSpec.WheelStrategyDashboard.Core.Rules;
using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>The saved rule set used when none is named: the PRD's defaults, saved on first use (FR-11).</summary>
// ;
public static class DefaultRuleSet
{
    /// <summary>Its name.</summary>
    public const string Name = "Default";

    /// <summary>The default rule set, tracked or stored; when there is none, a new one added to the context, unsaved.</summary>
    public static async Task<SavedRuleSet> FindOrAddAsync(WheelDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);
        var existing = db.SavedRuleSets.Local.SingleOrDefault(r => r.Name == Name)
            ?? await db.SavedRuleSets.SingleOrDefaultAsync(r => r.Name == Name, cancellationToken);
        if (existing is not null)
        {
            return existing;
        }

        var created = new SavedRuleSet { Name = Name, Rules = RuleSet.Default, CreatedAt = clock.GetUtcNow() };
        db.SavedRuleSets.Add(created);
        return created;
    }
}
