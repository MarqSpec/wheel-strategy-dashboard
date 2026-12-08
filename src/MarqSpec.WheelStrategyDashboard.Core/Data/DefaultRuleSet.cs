using MarqSpec.WheelStrategyDashboard.Core.Rules;
using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>
/// The saved rule set used when none is named: the PRD's defaults, saved on first use (FR-11). It keeps its name,
/// no other rule set may take that name in any case, and it cannot be archived, and an edit to it is what the next cycle, scan or backtest without a rule set uses (D-30).
/// </summary>
// ;
public static class DefaultRuleSet
{
    /// <summary>Its name.</summary>
    public const string Name = "Default";

    /// <summary>
    /// The default rule set's newest version. On first use it is saved here, under <see cref="RuleSetLock"/>, so
    /// concurrent first uses save one Default and every other waits for it and reads it. Call it before adding
    /// anything else to <paramref name="db"/>: a first use saves the context.
    /// </summary>
    public static async Task<SavedRuleSet> FindOrAddAsync(WheelDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);
        if (await NewestAsync(db.SavedRuleSets, cancellationToken) is { } existing)
        {
            return existing;
        }

        // Only the first use reaches here. The lock is held until the transaction ends: this one, or the caller's
        // when it already has one.
        await using var own = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        await RuleSetLock.TakeAsync(db, cancellationToken);
        var saved = await NewestAsync(db.SavedRuleSets, cancellationToken);
        if (saved is null)
        {
            saved = new SavedRuleSet { Name = Name, Rules = RuleSet.Default, CreatedAt = clock.GetUtcNow() };
            db.SavedRuleSets.Add(saved);
            await db.SaveChangesAsync(cancellationToken);
        }

        if (own is not null)
        {
            await own.CommitAsync(cancellationToken);
        }

        return saved;
    }

    /// <summary>Whether <paramref name="name"/> is the Default rule set's, in any case: no other rule set may take it.</summary>
    public static bool IsReserved(string name) => string.Equals(name?.Trim(), Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>The default rule set's newest version; null before it has been saved.</summary>
    public static Task<SavedRuleSet?> NewestAsync(IQueryable<SavedRuleSet> versions, CancellationToken cancellationToken) =>
        versions.Newest().SingleOrDefaultAsync(r => r.Name == Name, cancellationToken);
}
