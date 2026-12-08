using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.Positions;

/// <summary>A leg with every term it settles filled in from the option it settles.</summary>
/// <param name="Kind">What the leg did.</param>
/// <param name="Right">The right of the option the leg sold or settled.</param>
/// <param name="Strike">The strike sold, or of the option settled; for a share sale, the sale price per share.</param>
/// <param name="Expiry">The expiry sold, or of the option settled; for a share sale, the date it filled.</param>
/// <param name="Contracts">The contracts sold, bought back, rolled or settled: for a settling leg, the ones it settled.</param>
/// <param name="PremiumPerShare">Premium received per share; 0 when the leg sold nothing.</param>
/// <param name="BuyBackPerShare">Buy-back paid per share; 0 when the leg bought nothing back.</param>
/// <param name="Fees">Fees for the whole leg.</param>
/// <param name="FilledAt">When the trade filled.</param>
/// <param name="ReplacesIndex">The index of the leg that opened the option this leg settles; null for a sale.</param>
/// <param name="Net">The cash the leg moved, in dollars: premium and shares sold in, buy-backs, shares bought and fees out.</param>
public sealed record ResolvedLeg(
    LegKind Kind,
    OptionRight Right,
    decimal Strike,
    DateOnly Expiry,
    int Contracts,
    decimal PremiumPerShare,
    decimal BuyBackPerShare,
    decimal Fees,
    DateTimeOffset FilledAt,
    int? ReplacesIndex,
    decimal Net);

/// <summary>Legs that make a legal Wheel cycle, resolved, with the cycle's summary.</summary>
public sealed record ResolvedSequence(IReadOnlyList<ResolvedLeg> Legs, CycleSummary Summary);

// reference: REQUIREMENTS.md FR-8.1, FR-8.2;
/// <summary>
/// Checks a cycle's legs, in the order they happened, and resolves what each one settles. Refusals are field
/// errors on the leg being entered (the focus); a leg after it that it would make illegal is named under
/// <c>legs</c>.
/// </summary>
public static class LegSequence
{
    private const int Shares = WheelMath.SharesPerContract;

    /// <summary>Resolves <paramref name="legs"/>, whose leg at <paramref name="focus"/> is the one being entered.</summary>
    /// <exception cref="PositionsException">A term is missing or wrong, or a leg cannot follow the ones before it.</exception>
    public static ResolvedSequence Resolve(IReadOnlyList<LegInput> legs, int focus)
    {
        ArgumentNullException.ThrowIfNull(legs);
        ArgumentOutOfRangeException.ThrowIfNegative(focus);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(focus, Math.Max(legs.Count, 1));
        return Resolve(legs, (int?)focus);
    }

    /// <summary>
    /// Resolves <paramref name="legs"/> when no leg is being entered, as when one is voided: every refusal names
    /// its leg under <c>legs</c>.
    /// </summary>
    /// <exception cref="PositionsException">A leg has a wrong term, or cannot follow the ones before it.</exception>
    public static ResolvedSequence Resolve(IReadOnlyList<LegInput> legs) => Resolve(legs, focus: null);

    private static ResolvedSequence Resolve(IReadOnlyList<LegInput> legs, int? focus)
    {
        ArgumentNullException.ThrowIfNull(legs);
        if (legs.Count == 0)
        {
            throw new ArgumentException("A cycle needs at least one leg.", nameof(legs));
        }

        if (focus is { } entered && Check(legs[entered]) is { Count: > 0 } fieldErrors)
        {
            throw PositionsException.Validation(fieldErrors);
        }

        var cycleLegs = new List<CycleLeg>(legs.Count);
        var resolved = new List<ResolvedLeg>(legs.Count);
        OpenOption? open = null;
        int? openedBy = null;
        CycleSummary? summary = null;
        var sharesHeld = 0;
        for (var i = 0; i < legs.Count; i++)
        {
            var input = legs[i];
            if (i != focus && Check(input).Count > 0)
            {
                throw PositionsException.Validation("legs", $"Leg {i + 1} ({Label(input.Kind)}) has a term that is missing or wrong.");
            }

            if (i == focus && open is not null && input.Contracts > open.Contracts
                && input.Kind is LegKind.BuyToClose or LegKind.Expire or LegKind.Assignment or LegKind.CalledAway)
            {
                throw PositionsException.Validation(
                    "contracts", $"Only {open.Contracts} contract(s) are open; the leg cannot settle {input.Contracts}.");
            }

            cycleLegs.Add(ToCycleLeg(input));
            if (!CycleSummary.TryOf(cycleLegs, out summary, out var error))
            {
                throw i == focus
                    ? PositionsException.Validation("kind", error)
                    : PositionsException.Validation("legs", $"Leg {i + 1} ({Label(input.Kind)}): {error}");
            }

            resolved.Add(Resolve(input, open, openedBy, sharesHeld));

            // A leg that settles part of the option leaves the rest open: it was still opened by the same leg.
            if (input.Kind is LegKind.SellCashSecuredPut or LegKind.SellCoveredCall or LegKind.Roll)
            {
                openedBy = i;
            }

            open = summary.OpenOption;
            sharesHeld = summary.SharesHeld;
        }

        return new ResolvedSequence(resolved, summary!);
    }

    /// <summary>How the kind reads in a sentence.</summary>
    public static string Label(LegKind kind) => kind switch
    {
        LegKind.SellCashSecuredPut => "cash-secured put",
        LegKind.SellCoveredCall => "covered call",
        LegKind.BuyToClose => "buy to close",
        LegKind.Roll => "roll",
        LegKind.Expire => "expiry",
        LegKind.Assignment => "assignment",
        LegKind.CalledAway => "called away",
        LegKind.SharesSold => "shares sold",
        _ => kind.ToString(),
    };

    private static Dictionary<string, string[]> Check(LegInput leg)
    {
        var errors = new Dictionary<string, string[]>();
        void Add(string field, string message) => errors[field] = [message];

        if (!Enum.IsDefined(leg.Kind))
        {
            Add("kind", "The leg's kind is not one a Wheel cycle has.");
            return errors;
        }

        var sells = leg.Kind is LegKind.SellCashSecuredPut or LegKind.SellCoveredCall or LegKind.Roll;
        var buysBack = leg.Kind is LegKind.BuyToClose or LegKind.Roll;
        var settles = leg.Kind is LegKind.Expire or LegKind.Assignment or LegKind.CalledAway;

        if (sells)
        {
            if (leg.Strike is not { } strike)
            {
                Add("strike", "Enter the strike.");
            }
            else if (strike <= 0m)
            {
                Add("strike", "The strike must be above 0.");
            }

            if (leg.Expiry is not { } expiry)
            {
                Add("expiry", "Enter the expiry.");
            }
            else if (expiry < MarketDate.Of(leg.FilledAt))
            {
                Add("expiry", "The expiry cannot be before the fill date.");
            }

            if (leg.PremiumPerShare is not { } premium)
            {
                Add("premiumPerShare", "Enter the premium per share.");
            }
            else if (premium < 0m)
            {
                Add("premiumPerShare", "The premium per share cannot be negative.");
            }
        }

        if (sells || buysBack)
        {
            if (leg.Contracts is not { } contracts)
            {
                Add("contracts", "Enter the contracts.");
            }
            else if (contracts < 1)
            {
                Add("contracts", "The contracts must be at least 1.");
            }
        }
        else if (settles && leg.Contracts is < 1)
        {
            Add("contracts", "The contracts must be at least 1; leave them out to settle every open contract.");
        }

        if (buysBack)
        {
            if (leg.BuyBackPerShare is not { } buyBack)
            {
                Add("buyBackPerShare", "Enter the buy-back price per share.");
            }
            else if (buyBack < 0m)
            {
                Add("buyBackPerShare", "The buy-back price per share cannot be negative.");
            }
        }

        if (leg.Kind == LegKind.SharesSold)
        {
            if (leg.SalePricePerShare is not { } price)
            {
                Add("salePricePerShare", "Enter the sale price per share.");
            }
            else if (price <= 0m)
            {
                Add("salePricePerShare", "The sale price per share must be above 0.");
            }
        }

        if (leg.Fees < 0m)
        {
            Add("fees", "The fees cannot be negative.");
        }
        else if (leg.Kind == LegKind.Expire && leg.Fees != 0m)
        {
            Add("fees", "An expiry has no fees.");
        }

        return errors;
    }

    private static CycleLeg ToCycleLeg(LegInput leg) => leg.Kind switch
    {
        LegKind.SellCashSecuredPut =>
            CycleLeg.SellCashSecuredPut(leg.Strike!.Value, leg.Expiry!.Value, leg.Contracts!.Value, leg.PremiumPerShare!.Value, leg.Fees),
        LegKind.SellCoveredCall =>
            CycleLeg.SellCoveredCall(leg.Strike!.Value, leg.Expiry!.Value, leg.Contracts!.Value, leg.PremiumPerShare!.Value, leg.Fees),
        LegKind.BuyToClose => CycleLeg.BuyToClose(leg.Contracts!.Value, leg.BuyBackPerShare!.Value, leg.Fees),
        LegKind.Roll => CycleLeg.Roll(
            leg.Contracts!.Value, leg.BuyBackPerShare!.Value, leg.Strike!.Value, leg.Expiry!.Value, leg.PremiumPerShare!.Value, leg.Fees),
        LegKind.Expire => CycleLeg.Expire(leg.Contracts),
        LegKind.Assignment => CycleLeg.Assignment(leg.Fees, leg.Contracts),
        LegKind.CalledAway => CycleLeg.CalledAway(leg.Fees, leg.Contracts),
        LegKind.SharesSold => CycleLeg.SharesSold(leg.SalePricePerShare!.Value, leg.Fees),
        _ => throw new ArgumentOutOfRangeException(nameof(leg), leg.Kind, "Unknown leg kind."),
    };

    // Called only once CycleSummary accepted the leg, so a settling leg always has the open option it settles and
    // a sale always has shares to sell (sharesHeld, before the leg).
    private static ResolvedLeg Resolve(LegInput leg, OpenOption? open, int? openedBy, int sharesHeld)
    {
        switch (leg.Kind)
        {
            case LegKind.SharesSold:
                {
                    // A sale is stored as a called-away leg is (NFR-4): the price the shares changed hands at as the
                    // strike, the shares as contracts of 100 and the call right; its expiry is the sale's date.
                    var price = leg.SalePricePerShare!.Value;
                    return new ResolvedLeg(
                        leg.Kind, OptionRight.Call, price, MarketDate.Of(leg.FilledAt), sharesHeld / Shares, 0m, 0m, leg.Fees, leg.FilledAt,
                        null, (price * sharesHeld) - leg.Fees);
                }

            case LegKind.SellCashSecuredPut or LegKind.SellCoveredCall:
                {
                    var contracts = leg.Contracts!.Value;
                    var premium = leg.PremiumPerShare!.Value;
                    var right = leg.Kind == LegKind.SellCashSecuredPut ? OptionRight.Put : OptionRight.Call;
                    return new ResolvedLeg(
                        leg.Kind, right, leg.Strike!.Value, leg.Expiry!.Value, contracts, premium, 0m, leg.Fees, leg.FilledAt, null,
                        (premium * Shares * contracts) - leg.Fees);
                }

            case LegKind.Roll:
                {
                    var contracts = leg.Contracts!.Value;
                    var premium = leg.PremiumPerShare!.Value;
                    var buyBack = leg.BuyBackPerShare!.Value;
                    return new ResolvedLeg(
                        leg.Kind, open!.Right, leg.Strike!.Value, leg.Expiry!.Value, contracts, premium, buyBack, leg.Fees, leg.FilledAt,
                        openedBy, ((premium - buyBack) * Shares * contracts) - leg.Fees);
                }

            default:
                {
                    var settled = open!;
                    var contracts = leg.Contracts ?? settled.Contracts;
                    var buyBack = leg.Kind == LegKind.BuyToClose ? leg.BuyBackPerShare!.Value : 0m;
                    var notional = settled.Strike * Shares * contracts;
                    var net = leg.Kind switch
                    {
                        LegKind.BuyToClose => -(buyBack * Shares * contracts) - leg.Fees,
                        LegKind.Assignment => -notional - leg.Fees,
                        LegKind.CalledAway => notional - leg.Fees,
                        _ => -leg.Fees,
                    };
                    return new ResolvedLeg(
                        leg.Kind, settled.Right, settled.Strike, settled.Expiry, contracts, 0m, buyBack, leg.Fees, leg.FilledAt,
                        openedBy, net);
                }
        }
    }
}
