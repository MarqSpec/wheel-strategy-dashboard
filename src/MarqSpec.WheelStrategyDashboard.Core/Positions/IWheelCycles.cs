namespace MarqSpec.WheelStrategyDashboard.Core.Positions;

/// <summary>Which cycles a list returns.</summary>
public enum CycleFilter
{
    /// <summary>Every cycle: open, closed and void.</summary>
    All,

    /// <summary>Only cycles still running.</summary>
    Open,

    /// <summary>Only closed cycles.</summary>
    Closed,

    /// <summary>Only cycles the user marked void; open and closed leave them out.</summary>
    Void,
}

/// <summary>One page of cycles, newest first.</summary>
/// <param name="Items">The cycles on this page.</param>
/// <param name="NextCursor">Pass as <c>cursor</c> for the next page; null on the last page.</param>
public sealed record CyclePage(IReadOnlyList<CycleView> Items, long? NextCursor);

/// <summary>A new cycle: its first leg, a cash-secured put already sold at the broker.</summary>
/// <param name="Underlying">The ticker, upper case.</param>
/// <param name="RuleSetId">The saved rule set whose cutoffs apply; null for the default rule set.</param>
/// <param name="ScanCandidateId">The scan candidate the put was chosen from, if any.</param>
/// <param name="FirstLeg">The cash-secured put.</param>
public sealed record OpenCycleRequest(string Underlying, long? RuleSetId, long? ScanCandidateId, LegInput FirstLeg);

// reference: REQUIREMENTS.md UC-2, FR-8, FR-9, FR-10;
/// <summary>
/// The user's Wheel cycles and the legs they record by hand (D-3). Every write changes only the user's own
/// records; nothing here places, changes or cancels an order (D-8). Refusals are <see cref="PositionsException"/>.
/// </summary>
public interface IWheelCycles
{
    /// <summary>The largest page <see cref="ListAsync"/> returns.</summary>
    const int MaxLimit = 200;

    /// <summary>The page size when the caller names none.</summary>
    const int DefaultLimit = 50;

    /// <summary>Cycles, newest first, at most <paramref name="limit"/> after <paramref name="cursor"/>.</summary>
    Task<CyclePage> ListAsync(CycleFilter filter, int limit, long? cursor, CancellationToken cancellationToken);

    /// <summary>One cycle.</summary>
    Task<CycleView> GetAsync(long cycleId, CancellationToken cancellationToken);

    /// <summary>Opens a cycle with its first cash-secured put.</summary>
    Task<CycleView> OpenAsync(OpenCycleRequest request, CancellationToken cancellationToken);

    /// <summary>Records a leg of a cycle; it may fill before legs already recorded.</summary>
    Task<CycleView> RecordLegAsync(long cycleId, LegInput leg, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a recorded leg, kind included; the whole cycle must still be legal. The leg's terms before the edit
    /// are kept as a revision.
    /// </summary>
    Task<CycleView> EditLegAsync(long cycleId, long legId, LegInput leg, CancellationToken cancellationToken);

    /// <summary>
    /// Marks a leg recorded by mistake void: it stays on record and listed, and the cycle is checked without it.
    /// Voiding a void leg changes nothing.
    /// </summary>
    Task<CycleView> VoidLegAsync(long cycleId, long legId, string? reason, CancellationToken cancellationToken);

    /// <summary>Counts a void leg again; the whole cycle must still be legal. Restoring a leg that counts changes nothing.</summary>
    Task<CycleView> RestoreLegAsync(long cycleId, long legId, CancellationToken cancellationToken);

    /// <summary>
    /// Marks a cycle recorded by mistake void: it stays on record, is listed only as void and takes no leg until it is
    /// restored. Voiding a void cycle changes nothing.
    /// </summary>
    Task<CycleView> VoidCycleAsync(long cycleId, string? reason, CancellationToken cancellationToken);

    /// <summary>Counts a void cycle again. Restoring a cycle that counts changes nothing.</summary>
    Task<CycleView> RestoreCycleAsync(long cycleId, CancellationToken cancellationToken);

    /// <summary>Each void and restore of a cycle, oldest first.</summary>
    Task<IReadOnlyList<CycleRevisionView>> ListCycleRevisionsAsync(long cycleId, CancellationToken cancellationToken);

    /// <summary>A leg's terms before each change the user made to it, oldest first.</summary>
    Task<IReadOnlyList<LegRevisionView>> ListLegRevisionsAsync(long cycleId, long legId, CancellationToken cancellationToken);

    /// <summary>Links the cycle to the scan candidate it came from, or unlinks it with null.</summary>
    Task<CycleView> LinkScanCandidateAsync(long cycleId, long? scanCandidateId, CancellationToken cancellationToken);

    /// <summary>Every saved rule set, by name. The default one is saved when a cycle first opens without naming one.</summary>
    Task<IReadOnlyList<RuleSetView>> ListRuleSetsAsync(CancellationToken cancellationToken);
}
