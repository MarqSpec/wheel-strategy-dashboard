using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.Positions;

/// <summary>One price and where it came from.</summary>
/// <param name="Value">The price, per share.</param>
/// <param name="Freshness">Live, delayed or simulated (FR-17).</param>
/// <param name="AsOf">When the price was quoted.</param>
public sealed record PricePoint(decimal Value, DataFreshness Freshness, DateTimeOffset AsOf);

/// <summary>The prices an open cycle is shown against; each is null when it could not be read.</summary>
/// <param name="Underlying">The underlying's last price.</param>
/// <param name="OptionBuyBack">What the open option would cost to buy back: its ask, per share.</param>
/// <param name="Entry">The underlying's close on the day the cycle opened.</param>
public sealed record CyclePrices(PricePoint? Underlying, PricePoint? OptionBuyBack, PricePoint? Entry)
{
    /// <summary>No prices at all.</summary>
    public static CyclePrices None { get; } = new(null, null, null);
}

/// <summary>What to price for one open cycle.</summary>
/// <param name="Underlying">The ticker.</param>
/// <param name="OpenedOn">The New York date the cycle opened.</param>
/// <param name="OpenOption">The option still open, or null.</param>
/// <param name="NeedsEntry">False when the entry price is already known (a linked scan candidate carries it).</param>
public sealed record CyclePriceRequest(string Underlying, DateOnly OpenedOn, OpenOption? OpenOption, bool NeedsEntry);

// reference: REQUIREMENTS.md FR-9, FR-17;
/// <summary>
/// Reads the prices an open cycle's cutoffs are checked against. An implementation returns null for any price it
/// cannot read and never throws for a provider that is down: the cycle is still shown, with the price missing.
/// </summary>
public interface ICyclePrices
{
    /// <summary>The prices for <paramref name="request"/>.</summary>
    Task<CyclePrices> GetAsync(CyclePriceRequest request, CancellationToken cancellationToken);
}
