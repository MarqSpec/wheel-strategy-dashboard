using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.Positions;

// reference: REQUIREMENTS.md FR-8.1;
/// <summary>
/// A leg as it is entered: a trade already made at the broker (D-8), with each term optional so a missing one is
/// reported on its own field. Prices are per share; fees are in dollars for the whole leg.
/// </summary>
/// <param name="Kind">What the leg did.</param>
/// <param name="FilledAt">When the trade filled.</param>
/// <param name="Fees">Fees and commissions for the whole leg.</param>
/// <param name="Contracts">
/// Contracts sold, bought back or rolled; for an expiry, assignment or called away, the contracts settled, or null to
/// settle every open contract.
/// </param>
/// <param name="Strike">The strike of the option sold (the new strike for a roll).</param>
/// <param name="Expiry">The expiry of the option sold (the new expiry for a roll).</param>
/// <param name="PremiumPerShare">The premium received for the option sold.</param>
/// <param name="BuyBackPerShare">The price paid to buy the open option back.</param>
/// <param name="SalePricePerShare">The price every share held was sold at, for a shares-sold leg.</param>
public sealed record LegInput(
    LegKind Kind,
    DateTimeOffset FilledAt,
    decimal Fees,
    int? Contracts = null,
    decimal? Strike = null,
    DateOnly? Expiry = null,
    decimal? PremiumPerShare = null,
    decimal? BuyBackPerShare = null,
    decimal? SalePricePerShare = null);
