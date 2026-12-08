namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>One pass of the Wheel on one underlying, made of the legs the user recorded (FR-8, FR-10).</summary>
public sealed class WheelCycle
{
    /// <summary>The cycle's key.</summary>
    public long Id { get; init; }

    /// <summary>The underlying's ticker.</summary>
    public required string Underlying { get; init; }

    /// <summary>When the cycle's first cash-secured put was sold (UTC).</summary>
    public DateTimeOffset OpenedAt { get; init; }

    /// <summary>
    /// When the cycle closed (UTC), the fill time of the leg that left no shares held and no option open (FR-8.2);
    /// null while the cycle is open.
    /// </summary>
    public DateTimeOffset? ClosedAt { get; set; }

    /// <summary>The rule set whose cutoffs the cycle is held to.</summary>
    public long SavedRuleSetId { get; set; }

    /// <summary>The rule set whose cutoffs the cycle is held to.</summary>
    public SavedRuleSet? SavedRuleSet { get; set; }

    /// <summary>The scan candidate the cycle was opened from, when the user linked one (FR-10).</summary>
    public long? ScanCandidateId { get; set; }

    /// <summary>The scan candidate the cycle was opened from, when the user linked one (FR-10).</summary>
    public ScanCandidate? ScanCandidate { get; set; }

    /// <summary>The cycle's legs.</summary>
    public ICollection<Leg> Legs { get; init; } = [];

    /// <summary>
    /// When the user marked the cycle void (UTC): one recorded by mistake. A void cycle stays on record, is listed
    /// only as void, takes no new leg and counts towards no outcome; null while it counts.
    /// </summary>
    public DateTimeOffset? VoidedAt { get; set; }

    /// <summary>Why the user voided the cycle, if they said; null while it counts.</summary>
    public string? VoidReason { get; set; }

    /// <summary>Each void and restore of the cycle, as it happened.</summary>
    public ICollection<CycleRevision> Revisions { get; init; } = [];
}
