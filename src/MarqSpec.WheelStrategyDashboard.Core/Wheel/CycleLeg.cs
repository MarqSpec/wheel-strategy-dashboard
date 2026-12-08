namespace MarqSpec.WheelStrategyDashboard.Core.Wheel;

// reference: REQUIREMENTS.md Glossary (cycle, roll, premium);
/// <summary>
/// One leg of a Wheel cycle. Built only through the factories, so each kind carries the fields it needs. Prices
/// are per share and fees are in dollars for the whole leg; an assignment, expiry or called-away leg takes its
/// strike from the option it settles and settles the contracts it names, or every open contract when it names
/// none, and a shares-sold leg sells every share held.
/// </summary>
public sealed record CycleLeg
{
    private CycleLeg(LegKind kind)
    {
        Kind = kind;
    }

    /// <summary>What the leg did.</summary>
    public LegKind Kind { get; }

    /// <summary>Contracts sold, bought back, rolled or settled; null when the leg settles every open contract.</summary>
    public int? Contracts { get; private init; }

    /// <summary>The strike of the option the leg sells; null when it sells none.</summary>
    public decimal? Strike { get; private init; }

    /// <summary>The expiry of the option the leg sells; null when it sells none.</summary>
    public DateOnly? Expiry { get; private init; }

    /// <summary>The premium received for the option the leg sells, per share.</summary>
    public decimal PremiumPerShare { get; private init; }

    /// <summary>The price paid to buy the open option back, per share.</summary>
    public decimal BuyBackPerShare { get; private init; }

    /// <summary>The price the shares were sold at, per share, for a shares-sold leg.</summary>
    public decimal SalePricePerShare { get; private init; }

    /// <summary>The fees and commissions for the whole leg, in dollars.</summary>
    public decimal Fees { get; private init; }

    /// <summary>A cash-secured put sold.</summary>
    public static CycleLeg SellCashSecuredPut(decimal strike, DateOnly expiry, int contracts, decimal premiumPerShare, decimal fees) =>
        Sell(LegKind.SellCashSecuredPut, strike, expiry, contracts, premiumPerShare, fees);

    /// <summary>A covered call sold against shares held.</summary>
    public static CycleLeg SellCoveredCall(decimal strike, DateOnly expiry, int contracts, decimal premiumPerShare, decimal fees) =>
        Sell(LegKind.SellCoveredCall, strike, expiry, contracts, premiumPerShare, fees);

    /// <summary>The open option bought back at <paramref name="pricePerShare"/>.</summary>
    public static CycleLeg BuyToClose(int contracts, decimal pricePerShare, decimal fees)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(contracts);
        ArgumentOutOfRangeException.ThrowIfNegative(pricePerShare);
        ArgumentOutOfRangeException.ThrowIfNegative(fees);
        return new CycleLeg(LegKind.BuyToClose) { Contracts = contracts, BuyBackPerShare = pricePerShare, Fees = fees };
    }

    /// <summary>The open option bought back and another of the same right sold at a new strike and expiry.</summary>
    public static CycleLeg Roll(
        int contracts, decimal buyBackPerShare, decimal newStrike, DateOnly newExpiry, decimal newPremiumPerShare, decimal fees)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(buyBackPerShare);
        var sold = Sell(LegKind.Roll, newStrike, newExpiry, contracts, newPremiumPerShare, fees);
        return sold with { BuyBackPerShare = buyBackPerShare };
    }

    /// <summary>
    /// <paramref name="contracts"/> of the open option expired worthless; every open contract when null.
    /// </summary>
    public static CycleLeg Expire(int? contracts = null) => Settle(LegKind.Expire, 0m, contracts);

    /// <summary>
    /// <paramref name="contracts"/> of the open put assigned, every open contract when null: the shares bought at
    /// its strike.
    /// </summary>
    public static CycleLeg Assignment(decimal fees, int? contracts = null) => Settle(LegKind.Assignment, fees, contracts);

    /// <summary>
    /// <paramref name="contracts"/> of the open call assigned, every open contract when null: the shares sold at
    /// its strike.
    /// </summary>
    public static CycleLeg CalledAway(decimal fees, int? contracts = null) => Settle(LegKind.CalledAway, fees, contracts);

    /// <summary>Every share held sold outright at <paramref name="pricePerShare"/>.</summary>
    public static CycleLeg SharesSold(decimal pricePerShare, decimal fees)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pricePerShare);
        return Settle(LegKind.SharesSold, fees) with { SalePricePerShare = pricePerShare };
    }

    private static CycleLeg Sell(LegKind kind, decimal strike, DateOnly expiry, int contracts, decimal premiumPerShare, decimal fees)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(strike);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(contracts);
        ArgumentOutOfRangeException.ThrowIfNegative(premiumPerShare);
        ArgumentOutOfRangeException.ThrowIfNegative(fees);
        return new CycleLeg(kind)
        {
            Contracts = contracts,
            Strike = strike,
            Expiry = expiry,
            PremiumPerShare = premiumPerShare,
            Fees = fees,
        };
    }

    private static CycleLeg Settle(LegKind kind, decimal fees, int? contracts = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fees);
        if (contracts is { } count)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count, nameof(contracts));
        }

        return new CycleLeg(kind) { Fees = fees, Contracts = contracts };
    }
}
