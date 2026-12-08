namespace MarqSpec.WheelStrategyDashboard.Core.Data;

// reference: REQUIREMENTS.md FR-4 (D-29);
/// <summary>
/// The scheduled scan's own settings, kept across restarts: whether it is paused, and the filter it repeats. One row;
/// a scan on demand never changes it (FR-4).
/// </summary>
public sealed class ScanScheduleState
{
    /// <summary>The key of the one row: always <see cref="RowId"/>.</summary>
    public const int RowId = 1;

    /// <summary>The row's key; always 1, as there is one schedule.</summary>
    public int Id { get; init; }

    /// <summary>Whether the user has paused the scheduled scan; a scan on demand runs either way.</summary>
    public bool Paused { get; set; }

    /// <summary>
    /// The <c>ScanFilter</c> document the scheduled scan repeats, as the user pinned it (D-7); null until one is pinned,
    /// and while null no scheduled scan starts.
    /// </summary>
    public string? FilterJson { get; set; }

    /// <summary>When the filter was pinned (UTC); null with <see cref="FilterJson"/>.</summary>
    public DateTimeOffset? FilterPinnedAt { get; set; }

    /// <summary>When the row last changed (UTC): a pin, a pause or a resume.</summary>
    public DateTimeOffset ChangedAt { get; set; }
}
