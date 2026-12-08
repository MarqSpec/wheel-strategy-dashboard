using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.Core.RuleSets;

// reference: REQUIREMENTS.md FR-26;
/// <summary>
/// <see cref="IRuleSets"/> over the Postgres store (D-30). Every write holds one transaction-scoped advisory lock,
/// so two writes never both read the same newest version or both take one name.
/// </summary>
public sealed class RuleSetService(WheelDbContext db, TimeProvider clock) : IRuleSets
{
    /// <summary>The refusal of a write that names a version an edit has since replaced.</summary>
    public const string NotNewest = "The rule set has been edited since; reload it and change its newest version.";

    /// <summary>The refusal of a name that is the Default rule set's, in any case.</summary>
    public const string ReservedName = "\"Default\" is the name of the rule set used when none is named; choose another.";

    /// <summary>The refusal of an edit to an archived rule set.</summary>
    public const string IsArchived = "The rule set is archived and can no longer be edited.";

    /// <inheritdoc/>
    public async Task<IReadOnlyList<RuleSetView>> ListAsync(bool includeArchived, CancellationToken cancellationToken)
    {
        var newest = db.SavedRuleSets.AsNoTracking().Newest();
        if (!includeArchived)
        {
            newest = newest.Where(r => r.ArchivedAt == null);
        }

        var sets = await newest.OrderBy(r => r.Name).ThenBy(r => r.SetId).ToListAsync(cancellationToken);
        return [.. sets.Select(RuleSetView.Of)];
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<RuleSetView>> ListVersionsAsync(long ruleSetId, CancellationToken cancellationToken)
    {
        var setId = await db.SavedRuleSets.Where(r => r.Id == ruleSetId).Select(r => (long?)r.SetId)
            .SingleOrDefaultAsync(cancellationToken) ?? throw RuleSetException.NotFound();
        var versions = await db.SavedRuleSets.AsNoTracking().Where(r => r.SetId == setId).OrderBy(r => r.Version)
            .ToListAsync(cancellationToken);
        return [.. versions.Select(RuleSetView.Of)];
    }

    /// <inheritdoc/>
    public async Task<RuleSetView> CreateAsync(RuleSetInput input, CancellationToken cancellationToken)
    {
        var name = Checked(input);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(cancellationToken);
        await RefuseTakenNameAsync(name, setId: null, isDefault: false, cancellationToken);

        var created = new SavedRuleSet { Name = name, Rules = input.Rules, CreatedAt = clock.GetUtcNow() };
        db.SavedRuleSets.Add(created);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return RuleSetView.Of(created);
    }

    /// <inheritdoc/>
    public async Task<RuleSetView> EditAsync(long ruleSetId, RuleSetInput input, CancellationToken cancellationToken)
    {
        var name = Checked(input);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(cancellationToken);
        var newest = await NewestNamedAsync(ruleSetId, cancellationToken);
        if (newest.ArchivedAt is not null)
        {
            throw RuleSetException.Conflict(IsArchived);
        }

        if (name == newest.Name && input.Rules == newest.Rules)
        {
            return RuleSetView.Of(newest);
        }

        if (newest.Name == DefaultRuleSet.Name && name != DefaultRuleSet.Name)
        {
            throw RuleSetException.Validation("name", "The Default rule set keeps its name: it is the one used when none is named.");
        }

        await RefuseTakenNameAsync(name, newest.SetId, newest.Name == DefaultRuleSet.Name, cancellationToken);
        var next = new SavedRuleSet
        {
            SetId = newest.SetId,
            Version = newest.Version + 1,
            Name = name,
            Rules = input.Rules,
            CreatedAt = clock.GetUtcNow(),
        };
        db.SavedRuleSets.Add(next);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return RuleSetView.Of(next);
    }

    /// <inheritdoc/>
    public async Task<RuleSetView> ArchiveAsync(long ruleSetId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(cancellationToken);
        var newest = await NewestNamedAsync(ruleSetId, cancellationToken);
        if (newest.Name == DefaultRuleSet.Name)
        {
            throw RuleSetException.Conflict("The Default rule set cannot be archived: it is the one used when none is named.");
        }

        if (newest.ArchivedAt is null)
        {
            newest.ArchivedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return RuleSetView.Of(newest);
    }

    private static string Checked(RuleSetInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Errors() is { Count: > 0 } errors)
        {
            throw RuleSetException.Validation(errors);
        }

        return input.Name.Trim();
    }

    // The version named, which must be its rule set's newest: a write to an older one would lose an edit.
    private async Task<SavedRuleSet> NewestNamedAsync(long ruleSetId, CancellationToken cancellationToken)
    {
        var named = await db.SavedRuleSets.SingleOrDefaultAsync(r => r.Id == ruleSetId, cancellationToken)
            ?? throw RuleSetException.NotFound();
        var newerExists = await db.SavedRuleSets.AnyAsync(
            r => r.SetId == named.SetId && r.Version > named.Version, cancellationToken);
        return newerExists ? throw RuleSetException.Conflict(NotNewest) : named;
    }

    // Names are compared without case among every other rule set's newest version, archived ones included. The
    // Default rule set's name is reserved whether or not it has been saved yet: a set that took it first would
    // become the default, and one named "default" would collide with it on first use.
    private async Task RefuseTakenNameAsync(string name, long? setId, bool isDefault, CancellationToken cancellationToken)
    {
        if (!isDefault && DefaultRuleSet.IsReserved(name))
        {
            throw RuleSetException.Validation("name", ReservedName);
        }

        var taken = await db.SavedRuleSets.AsNoTracking().Newest().Where(r => r.SetId != setId).Select(r => r.Name)
            .ToListAsync(cancellationToken);
        if (taken.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            throw RuleSetException.Validation("name", "Another rule set has that name.");
        }
    }

    private Task<int> LockAsync(CancellationToken cancellationToken) => RuleSetLock.TakeAsync(db, cancellationToken);
}
