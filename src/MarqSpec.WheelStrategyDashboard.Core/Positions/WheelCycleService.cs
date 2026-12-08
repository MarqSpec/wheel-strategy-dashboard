using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.Core.Positions;

// reference: REQUIREMENTS.md UC-2, FR-8, FR-9, FR-10;
/// <summary>
/// <see cref="IWheelCycles"/> over the Postgres store. A write locks its cycle's row for the length of its
/// transaction, so two legs recorded at once are checked one after the other. Nothing is deleted: a mistaken leg or
/// cycle is marked void, and every edit, void and restore keeps the leg's prior terms as a revision.
/// </summary>
public sealed class WheelCycleService(WheelDbContext db, ICyclePrices prices, TimeProvider clock) : IWheelCycles
{
    /// <summary>The name of the rule set a cycle gets when none is named (FR-11 defaults).</summary>
    public const string DefaultRuleSetName = DefaultRuleSet.Name;

    private const int MaxUnderlyingLength = 16;

    private const int MaxReasonLength = 200;

    /// <inheritdoc/>
    public async Task<CyclePage> ListAsync(CycleFilter filter, int limit, long? cursor, CancellationToken cancellationToken)
    {
        if (limit is < 1 or > IWheelCycles.MaxLimit)
        {
            throw PositionsException.Validation("limit", $"The limit must be between 1 and {IWheelCycles.MaxLimit}.");
        }

        var query = Cycles();
        query = filter switch
        {
            CycleFilter.Open => query.Where(c => c.ClosedAt == null && c.VoidedAt == null),
            CycleFilter.Closed => query.Where(c => c.ClosedAt != null && c.VoidedAt == null),
            CycleFilter.Void => query.Where(c => c.VoidedAt != null),
            _ => query,
        };
        if (cursor is { } after)
        {
            query = query.Where(c => c.Id < after);
        }

        var page = await query.OrderByDescending(c => c.Id).Take(limit + 1).ToListAsync(cancellationToken);
        var items = new List<CycleView>(Math.Min(page.Count, limit));
        foreach (var cycle in page.Take(limit))
        {
            items.Add(await ViewAsync(cycle, cancellationToken));
        }

        return new CyclePage(items, page.Count > limit ? page[limit - 1].Id : null);
    }

    /// <inheritdoc/>
    public async Task<CycleView> GetAsync(long cycleId, CancellationToken cancellationToken) =>
        await ViewAsync(await FindAsync(cycleId, cancellationToken), cancellationToken);

    /// <inheritdoc/>
    public async Task<CycleView> OpenAsync(OpenCycleRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var underlying = request.Underlying?.Trim().ToUpperInvariant() ?? string.Empty;
        if (underlying.Length is 0 or > MaxUnderlyingLength)
        {
            throw PositionsException.Validation("underlying", "Enter the ticker.");
        }

        var sequence = LegSequence.Resolve([request.FirstLeg], focus: 0);
        // D-30: a new cycle takes the newest version of the set named and keeps it through later edits.
        var ruleSet = request.RuleSetId is { } ruleSetId
            ? (await db.SavedRuleSets.ForNewWorkAsync(ruleSetId, cancellationToken)) switch
            {
                { RuleSet: { } chosen } => chosen,
                { Error: var error } => throw PositionsException.Validation("ruleSetId", error ?? SavedRuleSetQueries.Unknown),
            }
            : await DefaultRuleSetAsync(cancellationToken);
        var candidate = request.ScanCandidateId is { } candidateId
            ? await CandidateAsync(candidateId, underlying, cancellationToken)
            : null;

        var cycle = new WheelCycle
        {
            Underlying = underlying,
            OpenedAt = request.FirstLeg.FilledAt.ToUniversalTime(),
            SavedRuleSet = ruleSet,
            ScanCandidate = candidate,
        };
        var leg = NewLeg(cycle);
        cycle.Legs.Add(leg);
        db.WheelCycles.Add(cycle);
        Store([leg], sequence, leg);
        await db.SaveChangesAsync(cancellationToken);
        return await ViewAsync(cycle, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<CycleView> RecordLegAsync(long cycleId, LegInput leg, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(leg);
        return WriteAsync(cycleId, cycle =>
        {
            var added = NewLeg(cycle);
            cycle.Legs.Add(added);
            Replace(cycle, added, leg);
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<CycleView> EditLegAsync(long cycleId, long legId, LegInput leg, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(leg);
        return WriteAsync(cycleId, cycle =>
        {
            var edited = LegOf(cycle, legId);
            if (edited.VoidedAt is not null)
            {
                throw PositionsException.Validation("leg", "The leg is void; restore it before editing it.");
            }

            var revision = LegRevision.Of(edited, LegChange.Edited, clock.GetUtcNow(), null);
            Replace(cycle, edited, leg);
            edited.Revisions.Add(revision);
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<CycleView> VoidLegAsync(long cycleId, long legId, string? reason, CancellationToken cancellationToken)
    {
        var why = Reason(reason);
        return WriteAsync(cycleId, cycle =>
        {
            var voided = LegOf(cycle, legId);
            if (voided.VoidedAt is not null)
            {
                return;
            }

            var counted = CycleViews.Counted(cycle.Legs.Where(l => l != voided));
            if (counted.Count == 0)
            {
                throw PositionsException.Validation("legs", "A cycle keeps at least one leg; void the cycle instead.");
            }

            var now = clock.GetUtcNow();
            var inputs = Inputs(cycle.Legs.Where(l => l.VoidedAt is null));
            Settle(cycle, [.. counted], LegSequence.Resolve([.. counted.Select(l => inputs[l])]), acted: null);
            voided.Revisions.Add(LegRevision.Of(voided, LegChange.Voided, now, why));
            voided.VoidedAt = now;
            voided.VoidReason = why;
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<CycleView> RestoreLegAsync(long cycleId, long legId, CancellationToken cancellationToken) =>
        WriteAsync(cycleId, cycle =>
        {
            var restored = LegOf(cycle, legId);
            if (restored.VoidedAt is null)
            {
                return;
            }

            var counted = CycleViews.Ordered(cycle.Legs.Where(l => l == restored || l.VoidedAt is null)).ToList();
            var focus = counted.IndexOf(restored);

            // The revision keeps the terms the leg had while void, before the cycle settles it again.
            var revision = LegRevision.Of(restored, LegChange.Restored, clock.GetUtcNow(), null);
            Settle(cycle, counted, LegSequence.Resolve(CycleViews.ToInputs(counted), focus), restored);
            restored.Revisions.Add(revision);
            restored.VoidedAt = null;
            restored.VoidReason = null;
        }, cancellationToken);

    /// <inheritdoc/>
    public Task<CycleView> VoidCycleAsync(long cycleId, string? reason, CancellationToken cancellationToken)
    {
        var why = Reason(reason);
        return WriteAsync(cycleId, cycle =>
        {
            if (cycle.VoidedAt is null)
            {
                var now = clock.GetUtcNow();
                cycle.Revisions.Add(new CycleRevision { Change = CycleChange.Voided, ChangedAt = now, Reason = why });
                cycle.VoidedAt = now;
                cycle.VoidReason = why;
            }
        }, cancellationToken, allowVoid: true);
    }

    /// <inheritdoc/>
    public Task<CycleView> RestoreCycleAsync(long cycleId, CancellationToken cancellationToken) =>
        WriteAsync(cycleId, cycle =>
        {
            if (cycle.VoidedAt is not null)
            {
                cycle.Revisions.Add(new CycleRevision
                {
                    Change = CycleChange.Restored,
                    ChangedAt = clock.GetUtcNow(),
                    Reason = cycle.VoidReason,
                });
                cycle.VoidedAt = null;
                cycle.VoidReason = null;
            }
        }, cancellationToken, allowVoid: true);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<CycleRevisionView>> ListCycleRevisionsAsync(long cycleId, CancellationToken cancellationToken)
    {
        if (!await db.WheelCycles.AnyAsync(c => c.Id == cycleId, cancellationToken))
        {
            throw PositionsException.NotFound("no cycle has that id.");
        }

        return await db.CycleRevisions.AsNoTracking()
            .Where(r => r.WheelCycleId == cycleId)
            .OrderBy(r => r.ChangedAt).ThenBy(r => r.Id)
            .Select(r => new CycleRevisionView(r.Id, r.Change, r.ChangedAt, r.Reason))
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<LegRevisionView>> ListLegRevisionsAsync(long cycleId, long legId, CancellationToken cancellationToken)
    {
        var leg = await db.Legs.AsNoTracking().Include(l => l.Revisions)
            .SingleOrDefaultAsync(l => l.Id == legId && l.WheelCycleId == cycleId, cancellationToken)
            ?? throw PositionsException.NotFound("the cycle has no leg with that id.");
        return [.. leg.Revisions.OrderBy(r => r.ChangedAt).ThenBy(r => r.Id).Select(CycleViews.ToView)];
    }

    /// <inheritdoc/>
    public async Task<CycleView> LinkScanCandidateAsync(long cycleId, long? scanCandidateId, CancellationToken cancellationToken)
    {
        // Under the cycle's row lock, as every other write is, so a void sent at the same moment cannot leave a void
        // cycle linked.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(cycleId, cancellationToken);
        var cycle = await FindAsync(cycleId, cancellationToken);
        if (cycle.VoidedAt is not null)
        {
            throw PositionsException.Validation("cycle", "The cycle is void; restore it first.");
        }

        cycle.ScanCandidate = scanCandidateId is { } id ? await CandidateAsync(id, cycle.Underlying, cancellationToken) : null;
        cycle.ScanCandidateId = scanCandidateId;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await ViewAsync(cycle, cancellationToken);
    }

    private IQueryable<WheelCycle> Cycles() =>
        db.WheelCycles.Include(c => c.Legs).Include(c => c.SavedRuleSet).Include(c => c.ScanCandidate);

    private async Task<WheelCycle> FindAsync(long cycleId, CancellationToken cancellationToken) =>
        await Cycles().SingleOrDefaultAsync(c => c.Id == cycleId, cancellationToken)
            ?? throw PositionsException.NotFound("no cycle has that id.");

    // Holds the cycle's row until the transaction ends, so two writes to one cycle run one after the other.
    private Task<int> LockAsync(long cycleId, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync(
            $"""SELECT 1 FROM "WheelCycle" WHERE "Id" = {cycleId} FOR UPDATE""", cancellationToken);

    private async Task<CycleView> WriteAsync(
        long cycleId, Action<WheelCycle> change, CancellationToken cancellationToken, bool allowVoid = false)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(cycleId, cancellationToken);
        var cycle = await FindAsync(cycleId, cancellationToken);
        if (cycle.VoidedAt is not null && !allowVoid)
        {
            throw PositionsException.Validation("cycle", "The cycle is void; restore it first.");
        }

        change(cycle);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await ViewAsync(cycle, cancellationToken);
    }

    // Puts `input` in place of `leg` (a new leg, or one being edited), checks the whole cycle in fill order, and
    // stores what each leg settles. Nothing is changed when the cycle would be illegal.
    private void Replace(WheelCycle cycle, Leg leg, LegInput input)
    {
        var filledAt = input.FilledAt.ToUniversalTime();
        var stored = Inputs(cycle.Legs.Where(l => l.Id != 0 && l.VoidedAt is null));
        var others = cycle.Legs.Where(l => l != leg && l.VoidedAt is null).Select(l => (Leg: l, Input: stored[l]));
        var ordered = others.Append((Leg: leg, Input: input with { FilledAt = filledAt }))
            .OrderBy(x => x.Input.FilledAt)

            // A new leg has no id yet; among legs filled at the same instant it goes last, as it was recorded last.
            .ThenBy(x => x.Leg.Id == 0 ? long.MaxValue : x.Leg.Id)
            .ToList();
        var focus = ordered.FindIndex(x => x.Leg == leg);
        var sequence = LegSequence.Resolve([.. ordered.Select(x => x.Input)], focus);

        Settle(cycle, [.. ordered.Select(x => x.Leg)], sequence, leg);
    }

    // Stores what each counted leg settles, and the cycle's open and close times from them. `acted` is the leg the
    // user changed, which keeps its own revision; any other recorded leg whose terms this changes gets an Adjusted one.
    private void Settle(WheelCycle cycle, List<Leg> legs, ResolvedSequence sequence, Leg? acted)
    {
        Store(legs, sequence, acted);
        db.Entry(cycle).Property(c => c.OpenedAt).CurrentValue = legs[0].FilledAt;
        cycle.ClosedAt = sequence.Summary.IsClosed ? legs[^1].FilledAt : null;
    }

    // Each stored leg's input, read in the order the legs were stored in, so a leg that settled every open contract
    // keeps doing so once the cycle around it changes.
    private static Dictionary<Leg, LegInput> Inputs(IEnumerable<Leg> legs)
    {
        var ordered = CycleViews.Ordered(legs);
        var inputs = CycleViews.ToInputs(ordered);
        return ordered.Select((leg, i) => (leg, i)).ToDictionary(x => x.leg, x => inputs[x.i]);
    }

    private static Leg LegOf(WheelCycle cycle, long legId) =>
        cycle.Legs.SingleOrDefault(l => l.Id == legId) ?? throw PositionsException.NotFound("the cycle has no leg with that id.");

    private static string? Reason(string? reason)
    {
        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length > MaxReasonLength
            ? throw PositionsException.Validation("reason", $"The reason must be {MaxReasonLength} characters or fewer.")
            : trimmed;
    }

    private void Store(List<Leg> legs, ResolvedSequence sequence, Leg? acted)
    {
        var now = clock.GetUtcNow();
        for (var i = 0; i < legs.Count; i++)
        {
            var resolved = sequence.Legs[i];
            var leg = legs[i];
            if (leg != acted && leg.Id != 0 && Differs(leg, resolved))
            {
                leg.Revisions.Add(LegRevision.Of(leg, LegChange.Adjusted, now, null));
            }

            var entry = db.Entry(leg);
            entry.Property(l => l.Kind).CurrentValue = resolved.Kind;
            entry.Property(l => l.Right).CurrentValue = resolved.Right;
            entry.Property(l => l.Strike).CurrentValue = resolved.Strike;
            entry.Property(l => l.Expiry).CurrentValue = resolved.Expiry;
            entry.Property(l => l.Contracts).CurrentValue = resolved.Contracts;
            entry.Property(l => l.PremiumPerShare).CurrentValue = resolved.PremiumPerShare;
            entry.Property(l => l.BuyBackPerShare).CurrentValue = resolved.BuyBackPerShare;
            entry.Property(l => l.Fees).CurrentValue = resolved.Fees;
            entry.Property(l => l.FilledAt).CurrentValue = resolved.FilledAt.ToUniversalTime();
            entry.Reference(l => l.ReplacesLeg).CurrentValue = resolved.ReplacesIndex is { } index ? legs[index] : null;
        }
    }

    private static bool Differs(Leg leg, ResolvedLeg resolved) =>
        leg.Kind != resolved.Kind
        || leg.Right != resolved.Right
        || leg.Strike != resolved.Strike
        || leg.Expiry != resolved.Expiry
        || leg.Contracts != resolved.Contracts
        || leg.PremiumPerShare != resolved.PremiumPerShare
        || leg.BuyBackPerShare != resolved.BuyBackPerShare
        || leg.Fees != resolved.Fees
        || leg.FilledAt != resolved.FilledAt.ToUniversalTime();

    private static Leg NewLeg(WheelCycle cycle) => new() { Underlying = cycle.Underlying, WheelCycle = cycle };

    private Task<SavedRuleSet> DefaultRuleSetAsync(CancellationToken cancellationToken) =>
        DefaultRuleSet.FindOrAddAsync(db, clock, cancellationToken);

    private async Task<ScanCandidate> CandidateAsync(long candidateId, string underlying, CancellationToken cancellationToken)
    {
        var candidate = await db.ScanCandidates.SingleOrDefaultAsync(c => c.Id == candidateId, cancellationToken)
            ?? throw PositionsException.Validation("scanCandidateId", "No scan candidate has that id.");
        if (!string.Equals(candidate.Underlying, underlying, StringComparison.Ordinal))
        {
            throw PositionsException.Validation("scanCandidateId", "The scan candidate is for another ticker.");
        }

        return candidate;
    }

    private async Task<CycleView> ViewAsync(WheelCycle cycle, CancellationToken cancellationToken)
    {
        var asOf = MarketDate.Of(clock.GetUtcNow());
        var shown = CyclePrices.None;
        if (cycle.ClosedAt is null && cycle.VoidedAt is null)
        {
            var counted = CycleViews.Counted(cycle.Legs);
            var summary = LegSequence.Resolve(CycleViews.ToInputs(counted), counted.Count - 1).Summary;
            shown = await prices.GetAsync(
                new CyclePriceRequest(cycle.Underlying, MarketDate.Of(cycle.OpenedAt), summary.OpenOption, cycle.ScanCandidate is null),
                cancellationToken);
        }

        return CycleViews.Build(cycle, shown, asOf);
    }
}
