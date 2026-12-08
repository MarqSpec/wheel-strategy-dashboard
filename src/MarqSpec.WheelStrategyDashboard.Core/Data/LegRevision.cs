using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>What happened to a leg (FR-8.4). Stored as text.</summary>
public enum LegChange
{
    /// <summary>The user corrected the leg's terms.</summary>
    Edited,

    /// <summary>The user marked the leg void.</summary>
    Voided,

    /// <summary>The user restored a void leg.</summary>
    Restored,

    /// <summary>
    /// The leg's stored terms changed because the user edited, voided or restored another leg of the cycle: an
    /// assignment's or a sale's contracts follow the put's, for example.
    /// </summary>
    Adjusted,
}

// reference: REQUIREMENTS.md FR-8.3, FR-8.4;
/// <summary>
/// A leg's terms as they stood just before they changed, so an edit or a void, of this leg or of another leg of its
/// cycle, never loses a recorded trade (NFR-4). Written once per change and never updated.
/// </summary>
public sealed class LegRevision
{
    /// <summary>The revision's key.</summary>
    public long Id { get; init; }

    /// <summary>The leg that changed.</summary>
    public long LegId { get; init; }

    /// <summary>The leg that changed.</summary>
    public Leg? Leg { get; init; }

    /// <summary>What changed the leg: the user edited, voided or restored it, or another leg of the cycle (adjusted).</summary>
    public LegChange Change { get; init; }

    /// <summary>When it changed (UTC).</summary>
    public DateTimeOffset ChangedAt { get; init; }

    /// <summary>The reason the user gave for a void; null otherwise.</summary>
    public string? Reason { get; init; }

    /// <summary>The leg's kind before the change.</summary>
    public LegKind Kind { get; init; }

    /// <summary>The leg's strike before the change.</summary>
    public decimal Strike { get; init; }

    /// <summary>The leg's expiry before the change.</summary>
    public DateOnly Expiry { get; init; }

    /// <summary>The leg's right before the change.</summary>
    public OptionRight Right { get; init; }

    /// <summary>The leg's contracts before the change.</summary>
    public int Contracts { get; init; }

    /// <summary>The leg's premium per share before the change.</summary>
    public decimal PremiumPerShare { get; init; }

    /// <summary>The leg's buy-back per share before the change.</summary>
    public decimal BuyBackPerShare { get; init; }

    /// <summary>The leg's fees before the change.</summary>
    public decimal Fees { get; init; }

    /// <summary>The leg's fill time before the change (UTC).</summary>
    public DateTimeOffset FilledAt { get; init; }

    /// <summary>A revision holding <paramref name="leg"/>'s terms as they stand now.</summary>
    public static LegRevision Of(Leg leg, LegChange change, DateTimeOffset changedAt, string? reason)
    {
        ArgumentNullException.ThrowIfNull(leg);
        return new LegRevision
        {
            Leg = leg,
            Change = change,
            ChangedAt = changedAt,
            Reason = reason,
            Kind = leg.Kind,
            Strike = leg.Strike,
            Expiry = leg.Expiry,
            Right = leg.Right,
            Contracts = leg.Contracts,
            PremiumPerShare = leg.PremiumPerShare,
            BuyBackPerShare = leg.BuyBackPerShare,
            Fees = leg.Fees,
            FilledAt = leg.FilledAt,
        };
    }
}
