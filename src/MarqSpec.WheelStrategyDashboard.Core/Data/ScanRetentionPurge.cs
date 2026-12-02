namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>The purge over <see cref="WheelDbContext"/> (D-6, FR-10).</summary>
public sealed class ScanRetentionPurge(WheelDbContext db) : IScanRetentionPurge
{
    /// <inheritdoc />
    public Task<(int Candidates, int Runs)> PurgeAsync(
        DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.PurgeScansStartedBeforeAsync(cutoff, batchSize, cancellationToken);
    }
}
