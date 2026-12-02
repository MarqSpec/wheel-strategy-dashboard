namespace MarqSpec.WheelStrategyDashboard.Core.Wheel;

/// <summary>
/// The short option a cycle holds open: what the rule set's cutoffs are measured against. After a roll it is the
/// option sold in the roll, with that option's premium.
/// </summary>
/// <param name="Right">A put before assignment, a call after it.</param>
/// <param name="Strike">The strike, per share.</param>
/// <param name="Expiry">The expiry date.</param>
/// <param name="Contracts">The number of contracts sold.</param>
/// <param name="PremiumPerShare">The premium received when it was sold, per share: its max profit.</param>
public sealed record OpenOption(OptionRight Right, decimal Strike, DateOnly Expiry, int Contracts, decimal PremiumPerShare)
{
    /// <summary>Calendar days from <paramref name="asOf"/> to the expiry; negative once it has passed.</summary>
    public int DaysToExpiry(DateOnly asOf) => Expiry.DayNumber - asOf.DayNumber;
}
