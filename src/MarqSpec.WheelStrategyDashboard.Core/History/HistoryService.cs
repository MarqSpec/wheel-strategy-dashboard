using System.Text.Json;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.Core.History;

/// <summary>What to measure: one ticker or all, over New York dates.</summary>
/// <param name="Ticker">One underlying; null for every ticker (overall).</param>
/// <param name="From">The first date, inclusive: a candidate's scan (a put's first scan of all), a cycle's close; null for no lower bound.</param>
/// <param name="To">The last date, inclusive; null for no upper bound.</param>
public sealed record HistoryQuery(string? Ticker, DateOnly? From, DateOnly? To);

/// <summary>The accuracy measures for one query.</summary>
/// <param name="MeasuredAt">When they were computed (UTC).</param>
/// <param name="Ticker">The ticker measured; null for overall.</param>
/// <param name="From">The query's first date.</param>
/// <param name="To">The query's last date.</param>
/// <param name="ThinBelow">A sample under this is flagged thin (FR-20).</param>
/// <param name="Freshness">Whether the paths the puts were followed on were live, delayed or simulated; empty when none was read.</param>
/// <param name="Tickers">Every ticker with a stored candidate or a linked closed cycle, for choosing one.</param>
/// <param name="ProjectedVsRealized">Projected against realized return.</param>
/// <param name="Assignment">The assignment rate by delta at entry.</param>
/// <param name="Picks">Every scanned put followed to expiry.</param>
/// <param name="Cutoffs">How often each cutoff fired.</param>
public sealed record HistoryView(
    DateTimeOffset MeasuredAt,
    string? Ticker,
    DateOnly? From,
    DateOnly? To,
    int ThinBelow,
    IReadOnlyList<DataFreshness> Freshness,
    IReadOnlyList<string> Tickers,
    ProjectedVsRealizedView ProjectedVsRealized,
    AssignmentCalibrationView Assignment,
    PicksView Picks,
    CutoffHitRateView Cutoffs);

// reference: REQUIREMENTS.md UC-3, FR-10, FR-12, FR-20;
/// <summary>
/// Reads what the measures need from the store and computes them. A put is counted once however many scans showed
/// it, as the first scan of all showed it: its delta, premium and rule set then; a date range keeps the puts whose
/// first scan falls in it. It reads no market data: each put's path is read once it has expired, by
/// <see cref="PutPathReader"/>.
/// </summary>
public sealed class HistoryService(WheelDbContext db, TimeProvider clock)
{
    /// <summary>The trading days the price change after a cutoff is measured over. Default 10.</summary>
    public const int DefaultFollowingDays = 10;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The measures for <paramref name="query"/>.</summary>
    public async Task<HistoryView> MeasureAsync(HistoryQuery query, int followingDays, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var now = clock.GetUtcNow();
        var today = MarketDate.Of(now);

        var cycles = await LinkedCyclesAsync(query, today, cancellationToken).ConfigureAwait(false);
        var (candidateCount, puts) = await PutsAsync(query, cancellationToken).ConfigureAwait(false);
        var paths = await PathsAsync(puts, cancellationToken).ConfigureAwait(false);

        var followed = new List<(FollowedPut Put, PutFollowUpResult Result)>();
        foreach (var put in puts)
        {
            if (paths.TryGetValue((put.Underlying, put.Expiry, put.Strike), out var path))
            {
                var withPath = put with { Days = Days(path.DaysJson), Freshness = path.Freshness };
                followed.Add((withPath, PutFollowUp.Of(withPath, followingDays)));
            }
        }

        var results = followed.Select(f => f.Result).ToList();
        return new HistoryView(
            now,
            query.Ticker,
            query.From,
            query.To,
            AccuracyMeasures.ThinBelow,
            [.. followed.Where(f => f.Put.Days.Count > 0).Select(f => f.Put.Freshness).Distinct().Order()],
            await TickersAsync(cancellationToken).ConfigureAwait(false),
            AccuracyMeasures.ProjectedVsRealized(cycles),
            AccuracyMeasures.AssignmentCalibration(followed),
            AccuracyMeasures.Picks(candidateCount, puts.Count, results),
            AccuracyMeasures.CutoffHitRate(results, followingDays));
    }

    /// <summary>The path a put's JSON column holds.</summary>
    public static IReadOnlyList<PathDay> Days(string json) =>
        JsonSerializer.Deserialize<List<PathDay>>(json, Json) ?? [];

    /// <summary>The JSON column for a path.</summary>
    public static string Write(IReadOnlyList<PathDay> days) => JsonSerializer.Serialize(days, Json);

    private async Task<List<LinkedCycleResult>> LinkedCyclesAsync(HistoryQuery query, DateOnly today, CancellationToken cancellationToken)
    {
        var cycles = db.WheelCycles.AsNoTracking()
            .Include(c => c.Legs)
            .Include(c => c.SavedRuleSet)
            .Include(c => c.ScanCandidate)
            .Where(c => c.ScanCandidateId != null && c.ClosedAt != null && c.VoidedAt == null);
        if (query.Ticker is { } ticker)
        {
            cycles = cycles.Where(c => c.Underlying == ticker);
        }

        if (query.From is { } from)
        {
            var since = MarketDate.AtNewYork(from, TimeSpan.Zero).ToUniversalTime();
            cycles = cycles.Where(c => c.ClosedAt >= since);
        }

        if (query.To is { } to)
        {
            var before = MarketDate.AtNewYork(to.AddDays(1), TimeSpan.Zero).ToUniversalTime();
            cycles = cycles.Where(c => c.ClosedAt < before);
        }

        var results = new List<LinkedCycleResult>();
        foreach (var cycle in await cycles.AsSplitQuery().ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            var view = CycleViews.Build(cycle, CyclePrices.None, today);
            if (view.Realized is not { } realized || cycle.ScanCandidate is not { } candidate)
            {
                continue;
            }

            // An early assignment or call-away is marked on the cycle's row.
            results.Add(new LinkedCycleResult(
                cycle.Id, cycle.Underlying, cycle.OpenedAt, cycle.ClosedAt!.Value, candidate.Id, candidate.QuotedAt,
                candidate.ProjectedAnnualizedReturn, candidate.PremiumPerShare, candidate.Collateral, candidate.Dte,
                realized.AnnualizedReturn, realized.Profit, realized.Capital, realized.DaysHeld,
                view.Legs.Any(leg => leg.VoidedAt is null && leg.Early)));
        }

        return results;
    }

    // The candidates in range, and the distinct puts whose first scan of all is in range, each as that scan showed it
    // (no path yet). The first scan is chosen before the range is applied, so a put is followed the same way whatever
    // dates are asked for.
    private async Task<(int Candidates, List<FollowedPut> Puts)> PutsAsync(HistoryQuery query, CancellationToken cancellationToken)
    {
        var candidates = db.ScanCandidates.AsNoTracking();
        if (query.Ticker is { } ticker)
        {
            candidates = candidates.Where(c => c.Underlying == ticker);
        }

        DateTimeOffset? since = query.From is { } from ? MarketDate.AtNewYork(from, TimeSpan.Zero).ToUniversalTime() : null;
        DateTimeOffset? before = query.To is { } to ? MarketDate.AtNewYork(to.AddDays(1), TimeSpan.Zero).ToUniversalTime() : null;
        if (query.From is { } earliest)
        {
            // A put first shown on or after `from` cannot expire before it, so older contracts need not be read.
            candidates = candidates.Where(c => c.Expiry >= earliest);
        }

        if (before is { } end)
        {
            candidates = candidates.Where(c => c.QuotedAt < end);
        }

        var rows = await candidates
            .Select(c => new
            {
                c.Id,
                c.Underlying,
                c.Strike,
                c.Expiry,
                c.QuotedAt,
                c.Delta,
                c.PremiumPerShare,
                c.ScanRun!.SavedRuleSetId,
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        bool InRange(DateTimeOffset quotedAt) => since is not { } start || quotedAt >= start;

        var firsts = rows
            .GroupBy(r => (r.Underlying, r.Expiry, r.Strike))
            .Select(g => g.OrderBy(r => r.QuotedAt).ThenBy(r => r.Id).First())
            .Where(r => InRange(r.QuotedAt))
            .ToList();

        var ruleSetIds = firsts.Select(r => r.SavedRuleSetId).Distinct().ToList();
        var cutoffs = await db.SavedRuleSets.AsNoTracking()
            .Where(r => ruleSetIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.Rules.Cutoffs, cancellationToken)
            .ConfigureAwait(false);

        var puts = firsts
            .Select(r => new FollowedPut(
                r.Underlying, r.Strike, r.Expiry, MarketDate.Of(r.QuotedAt), r.Delta, r.PremiumPerShare,
                cutoffs.GetValueOrDefault(r.SavedRuleSetId) ?? new Cutoffs(), [], DataFreshness.Simulated))
            .ToList();

        return (rows.Count(r => InRange(r.QuotedAt)), puts);
    }

    private async Task<Dictionary<(string, DateOnly, decimal), PutPath>> PathsAsync(List<FollowedPut> puts, CancellationToken cancellationToken)
    {
        if (puts.Count == 0)
        {
            return [];
        }

        var underlyings = puts.Select(p => p.Underlying).Distinct().ToList();
        var earliest = puts.Min(p => p.Expiry);
        var paths = await db.PutPaths.AsNoTracking()
            .Where(p => underlyings.Contains(p.Underlying) && p.Expiry >= earliest)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return paths.ToDictionary(p => (p.Underlying, p.Expiry, p.Strike));
    }

    private async Task<IReadOnlyList<string>> TickersAsync(CancellationToken cancellationToken)
    {
        var scanned = await db.ScanCandidates.AsNoTracking().Select(c => c.Underlying).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var traded = await db.WheelCycles.AsNoTracking()
            .Where(c => c.ScanCandidateId != null && c.ClosedAt != null && c.VoidedAt == null)
            .Select(c => c.Underlying).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. scanned.Union(traded).Order(StringComparer.Ordinal)];
    }
}
