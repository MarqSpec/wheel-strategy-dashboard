namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>
/// Deletes stored scans older than a cutoff (D-6). One call drains every eligible row, in batches, and a second
/// call with the same cutoff deletes nothing.
/// </summary>
public interface IScanRetentionPurge
{
    /// <summary>
    /// Deletes candidates of runs that started before <paramref name="cutoff"/>, except one a Wheel cycle is
    /// linked to (FR-10), then runs left with no candidates, then put paths no remaining candidate shows.
    /// Each statement removes at most <paramref name="batchSize"/> rows. Returns the candidates and runs deleted.
    /// </summary>
    Task<(int Candidates, int Runs)> PurgeAsync(DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken);
}
