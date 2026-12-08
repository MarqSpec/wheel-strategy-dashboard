using MarqSpec.WheelStrategyDashboard.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.Core.Scanning;

/// <summary>The scheduled scan's settings as the user left them.</summary>
/// <param name="Paused">Whether the user has paused it.</param>
/// <param name="Filter">The filter it repeats; null until one is pinned.</param>
/// <param name="FilterPinnedAt">When that filter was pinned, UTC; null with it.</param>
public sealed record ScanScheduleSettings(bool Paused, ScanFilter? Filter, DateTimeOffset? FilterPinnedAt)
{
    /// <summary>Before the user has changed anything: on, with no filter.</summary>
    public static readonly ScanScheduleSettings Initial = new(false, null, null);
}

// reference: REQUIREMENTS.md FR-4 (D-29);
/// <summary>
/// Keeps the scheduled scan's pause and pinned filter in the store, so both survive a restart. Only a pin changes the
/// filter: a scan on demand never does (FR-4). Each write is one upsert of the one row, so two at once cannot clash.
/// </summary>
public sealed class ScanScheduleStore(WheelDbContext db, TimeProvider clock)
{
    /// <summary>The settings now; <see cref="ScanScheduleSettings.Initial"/> when the row is missing.</summary>
    public async Task<ScanScheduleSettings> ReadAsync(CancellationToken cancellationToken)
    {
        var row = await db.ScanScheduleStates.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == ScanScheduleState.RowId, cancellationToken);
        return row is null
            ? ScanScheduleSettings.Initial
            : new ScanScheduleSettings(row.Paused, row.FilterJson is { } json ? ScanFilterDocument.Parse(json).Filter : null,
                row.FilterPinnedAt);
    }

    /// <summary>Pins <paramref name="filter"/> as the one the scheduled scan repeats; the pause is left as it was.</summary>
    public async Task<ScanScheduleSettings> PinAsync(ScanFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var json = ScanFilterDocument.Serialize(filter);
        var now = clock.GetUtcNow().ToUniversalTime();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "ScanScheduleState" ("Id", "Paused", "FilterJson", "FilterPinnedAt", "ChangedAt")
            VALUES ({ScanScheduleState.RowId}, false, CAST({json} AS jsonb), {now}, {now})
            ON CONFLICT ("Id") DO UPDATE SET "FilterJson" = EXCLUDED."FilterJson",
                "FilterPinnedAt" = EXCLUDED."FilterPinnedAt", "ChangedAt" = EXCLUDED."ChangedAt"
            """, cancellationToken);
        return await ReadAsync(cancellationToken);
    }

    /// <summary>Pauses the scheduled scan, or resumes it; the pinned filter is left as it was.</summary>
    public async Task<ScanScheduleSettings> SetPausedAsync(bool paused, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "ScanScheduleState" ("Id", "Paused", "FilterJson", "FilterPinnedAt", "ChangedAt")
            VALUES ({ScanScheduleState.RowId}, {paused}, NULL, NULL, {now})
            ON CONFLICT ("Id") DO UPDATE SET "Paused" = EXCLUDED."Paused", "ChangedAt" = EXCLUDED."ChangedAt"
            """, cancellationToken);
        return await ReadAsync(cancellationToken);
    }
}
