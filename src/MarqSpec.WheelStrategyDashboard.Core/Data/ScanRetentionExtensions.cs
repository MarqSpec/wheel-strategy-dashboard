using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>Deletes stored scans older than the retention period (D-6, <see cref="ScanRetentionOptions"/>).</summary>
public static class ScanRetentionExtensions
{
    /// <summary>
    /// Most rows of one kind a single delete statement removes. An operational bound, not the retention period
    /// (<see cref="ScanRetentionOptions.CandidateDays"/>). The same figure is the default of
    /// <c>ScanRetention__PurgeBatch</c>.
    /// </summary>
    public const int DefaultBatchSize = 100;

    /// <summary>
    /// Deletes every candidate of a run that started before <paramref name="cutoff"/>, except one a Wheel cycle
    /// is linked to (FR-10), then every such run left with no candidates, then every put path no candidate is left
    /// to show. Each statement is limited to <see cref="DefaultBatchSize"/> rows, and the call repeats
    /// until a pass deletes nothing, so a second call with the same cutoff deletes nothing. Returns the candidates
    /// and runs deleted.
    /// </summary>
    public static Task<(int Candidates, int Runs)> PurgeScansStartedBeforeAsync(
        this WheelDbContext db, DateTimeOffset cutoff, CancellationToken cancellationToken)
        => db.PurgeScansStartedBeforeAsync(cutoff, DefaultBatchSize, cancellationToken);

    /// <inheritdoc cref="PurgeScansStartedBeforeAsync(WheelDbContext, DateTimeOffset, CancellationToken)"/>
    /// <param name="db">The store.</param>
    /// <param name="cutoff">Runs that started before this instant are expired. One that started at it is kept.</param>
    /// <param name="batchSize">Most rows of one kind a single delete removes. At least 1.</param>
    /// <param name="cancellationToken">Stops between batches. Rows already deleted stay deleted.</param>
    public static async Task<(int Candidates, int Runs)> PurgeScansStartedBeforeAsync(
        this WheelDbContext db, DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        var candidates = 0;
        var runs = 0;
        while (true)
        {
            var (batchCandidates, batchRuns, batchPaths) =
                await db.PurgeOneBatchAsync(cutoff, batchSize, cancellationToken).ConfigureAwait(false);
            candidates += batchCandidates;
            runs += batchRuns;
            if (batchCandidates == 0 && batchRuns == 0 && batchPaths == 0)
            {
                return (candidates, runs);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>
    /// Deletes at most <paramref name="batchSize"/> expired unlinked candidates, then at most that many runs left
    /// empty, then at most that many put paths no remaining candidate shows. A candidate a Wheel cycle links, and
    /// a put path a remaining candidate shows, are not deleted.
    /// </summary>
    public static async Task<(int Candidates, int Runs, int Paths)> PurgeOneBatchAsync(
        this WheelDbContext db, DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        // The link is checked again on the delete: a cycle saved between the read and the delete keeps its candidate.
        var candidates = await DeleteByIdsAsync(
            db.ScanCandidates
                .Where(c => c.ScanRun!.StartedAt < cutoff)
                .Where(c => !db.WheelCycles.Any(w => w.ScanCandidateId == c.Id))
                .OrderBy(c => c.Id)
                .Select(c => c.Id),
            ids => db.ScanCandidates
                .Where(c => ids.Contains(c.Id))
                .Where(c => !db.WheelCycles.Any(w => w.ScanCandidateId == c.Id))
                .ExecuteDeleteAsync(cancellationToken),
            batchSize,
            cancellationToken).ConfigureAwait(false);

        var runs = await DeleteByIdsAsync(
            db.ScanRuns
                .Where(r => r.StartedAt < cutoff && !r.Candidates.Any())
                .OrderBy(r => r.Id)
                .Select(r => r.Id),
            ids => db.ScanRuns.Where(r => ids.Contains(r.Id) && !r.Candidates.Any()).ExecuteDeleteAsync(cancellationToken),
            batchSize,
            cancellationToken).ConfigureAwait(false);

        var paths = await DeleteByIdsAsync(
            db.PutPaths
                .Where(p => !db.ScanCandidates.Any(c => c.Underlying == p.Underlying && c.Expiry == p.Expiry && c.Strike == p.Strike))
                .OrderBy(p => p.Id)
                .Select(p => p.Id),
            ids => db.PutPaths
                .Where(p => ids.Contains(p.Id))
                .Where(p => !db.ScanCandidates.Any(c => c.Underlying == p.Underlying && c.Expiry == p.Expiry && c.Strike == p.Strike))
                .ExecuteDeleteAsync(cancellationToken),
            batchSize,
            cancellationToken).ConfigureAwait(false);

        return (candidates, runs, paths);
    }

    // Reads at most batchSize ids, then deletes those that still match, so one statement never covers the table.
    private static async Task<int> DeleteByIdsAsync(
        IQueryable<long> orderedIds,
        Func<List<long>, Task<int>> delete,
        int batchSize,
        CancellationToken cancellationToken)
    {
        var ids = await orderedIds.Take(batchSize).ToListAsync(cancellationToken).ConfigureAwait(false);
        return ids.Count == 0 ? 0 : await delete(ids).ConfigureAwait(false);
    }
}
