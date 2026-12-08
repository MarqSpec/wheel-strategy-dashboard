using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>
/// The one transaction-scoped advisory lock every rule-set write takes: a create, an edit, an archive, and the first
/// save of the Default rule set. Two writes holding it run one after the other, so neither reads a newest version or
/// a free name the other is about to take (D-30). It is released when the transaction ends.
/// </summary>
public static class RuleSetLock
{
    /// <summary>Waits for the lock; <paramref name="db"/> must be inside a transaction, or the lock ends at once.</summary>
    public static Task<int> TakeAsync(WheelDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext('SavedRuleSet'))", cancellationToken);
    }
}
