using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>
/// One recorded event of a Wheel cycle (FR-8.1). Every leg stores its option's underlying, strike, expiry, right,
/// contracts, premium per share, fees and fill time (NFR-4); an assignment or called-away leg names the option
/// that was assigned, and a shares-sold leg stores its sale price per share as the strike, its shares as
/// contracts of 100, the call right and the sale's date as the expiry, as a called-away leg would. The kinds
/// and the two per-share amounts are those of <see cref="CycleLeg"/>, so a stored leg reads back into the Wheel
/// math.
/// </summary>
public sealed class Leg
{
    /// <summary>The leg's key.</summary>
    public long Id { get; init; }

    /// <summary>The cycle the leg belongs to.</summary>
    public long WheelCycleId { get; init; }

    /// <summary>The cycle the leg belongs to.</summary>
    public WheelCycle? WheelCycle { get; init; }

    /// <summary>What the leg records.</summary>
    public LegKind Kind { get; init; }

    /// <summary>The underlying's ticker.</summary>
    public required string Underlying { get; init; }

    /// <summary>The option's strike; for a roll, the new option's; for a share sale, the sale price per share.</summary>
    public decimal Strike { get; init; }

    /// <summary>The option's expiration date; for a roll, the new option's; for a share sale, the date it filled.</summary>
    public DateOnly Expiry { get; init; }

    /// <summary>Put or call.</summary>
    public OptionRight Right { get; init; }

    /// <summary>The number of contracts; for a share sale, the shares sold in lots of 100.</summary>
    public int Contracts { get; init; }

    /// <summary>Premium collected per share by selling; for a roll, the new option's. Zero when nothing was sold.</summary>
    public decimal PremiumPerShare { get; init; }

    /// <summary>Price paid per share to buy an option back, for a buy to close or a roll. Zero otherwise.</summary>
    public decimal BuyBackPerShare { get; init; }

    /// <summary>Commissions and fees for the whole leg.</summary>
    public decimal Fees { get; init; }

    /// <summary>When the leg was filled (UTC).</summary>
    public DateTimeOffset FilledAt { get; init; }

    /// <summary>The leg this one closes or rolls, for a buy to close, a roll, an expiry or an assignment.</summary>
    public long? ReplacesLegId { get; init; }

    /// <summary>The leg this one closes or rolls.</summary>
    public Leg? ReplacesLeg { get; init; }

    /// <summary>
    /// When the user marked the leg void (UTC): a trade recorded by mistake. A void leg stays on record and listed,
    /// and is left out of the cycle's state and money; null while the leg counts.
    /// </summary>
    public DateTimeOffset? VoidedAt { get; set; }

    /// <summary>Why the user voided the leg, if they said; null while the leg counts.</summary>
    public string? VoidReason { get; set; }

    /// <summary>The leg's terms before each edit, void and restore, oldest first: every trade stays on record.</summary>
    public ICollection<LegRevision> Revisions { get; init; } = [];
}
