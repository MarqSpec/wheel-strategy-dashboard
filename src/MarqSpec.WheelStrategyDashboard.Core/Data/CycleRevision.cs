namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>What happened to a cycle (FR-8.4). Stored as text.</summary>
public enum CycleChange
{
    /// <summary>The user marked the cycle void.</summary>
    Voided,

    /// <summary>The user restored a void cycle.</summary>
    Restored,
}

// reference: REQUIREMENTS.md FR-8.3, FR-8.4;
/// <summary>
/// One void or restore of a cycle, so the cycle's marks stay on record as its legs' terms do (NFR-4). Written once
/// per change and never updated; a void or restore that changes nothing writes none.
/// </summary>
public sealed class CycleRevision
{
    /// <summary>The revision's key.</summary>
    public long Id { get; init; }

    /// <summary>The cycle that changed.</summary>
    public long WheelCycleId { get; init; }

    /// <summary>The cycle that changed.</summary>
    public WheelCycle? WheelCycle { get; init; }

    /// <summary>What the user did to the cycle.</summary>
    public CycleChange Change { get; init; }

    /// <summary>When the user did it (UTC).</summary>
    public DateTimeOffset ChangedAt { get; init; }

    /// <summary>
    /// The void's reason: the one given for a void, or for a restore the one the void it lifted carried. Null when
    /// none was given.
    /// </summary>
    public string? Reason { get; init; }
}
