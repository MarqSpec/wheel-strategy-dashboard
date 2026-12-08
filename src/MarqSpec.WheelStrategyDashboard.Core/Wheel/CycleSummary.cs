using System.Diagnostics.CodeAnalysis;

namespace MarqSpec.WheelStrategyDashboard.Core.Wheel;

// reference: REQUIREMENTS.md Glossary (cost basis, breakeven, cycle); FR-8.2, FR-9;
/// <summary>
/// A Wheel cycle's numbers, read from its legs in order. Net premium is every premium received less every
/// buy-back and every fee in the cycle, in dollars; cost basis per share is the assignment strike less that net
/// premium spread over the shares assigned. A leg that settles part of the open option leaves the rest open on the
/// same terms, so a cycle can hold shares and an open put at once.
/// </summary>
/// <param name="NetPremium">Premium received less buy-backs and all fees, in dollars.</param>
/// <param name="SharesHeld">Shares held now: assigned and not yet called away or sold.</param>
/// <param name="SharesAssigned">Every share the cycle's puts were assigned.</param>
/// <param name="OpenOption">The short option still open, or null.</param>
/// <param name="CostBasis">Per share, once shares were assigned; null before.</param>
/// <param name="Breakeven">
/// Per share: the cost basis while shares are held, even with part of the put still open, or the open put's strike
/// less the net premium per share of its open contracts before any assignment; null when neither applies.
/// </param>
/// <param name="IsClosed">True once no shares are held and no option is open.</param>
/// <param name="RealizedProfit">In dollars, once the cycle is closed; null while it is open.</param>
public sealed record CycleSummary(
    decimal NetPremium,
    int SharesHeld,
    int SharesAssigned,
    OpenOption? OpenOption,
    decimal? CostBasis,
    decimal? Breakeven,
    bool IsClosed,
    decimal? RealizedProfit)
{
    /// <summary>The summary of a cycle whose legs are <paramref name="legs"/>, in the order they happened.</summary>
    /// <exception cref="ArgumentException">The legs are not a sequence a Wheel cycle can have.</exception>
    public static CycleSummary Of(IEnumerable<CycleLeg> legs) =>
        TryOf(legs, out var summary, out var error) ? summary : throw new ArgumentException(error, nameof(legs));

    /// <summary>
    /// The summary of a cycle whose legs are <paramref name="legs"/>, or, when they are not a sequence a Wheel cycle
    /// can have, the sentence that says why the first refused leg cannot follow the ones before it.
    /// </summary>
    public static bool TryOf(
        IEnumerable<CycleLeg> legs,
        [NotNullWhen(true)] out CycleSummary? summary,
        [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(legs);

        summary = null;
        var state = new State();
        var first = true;
        foreach (var leg in legs)
        {
            ArgumentNullException.ThrowIfNull(leg, nameof(legs));
            error = state.Apply(leg, first);
            if (error is not null)
            {
                return false;
            }

            first = false;
        }

        if (first)
        {
            error = "A cycle needs at least one leg.";
            return false;
        }

        error = null;
        summary = state.Summary();
        return true;
    }

    private sealed class State
    {
        private const int Shares = WheelMath.SharesPerContract;

        private decimal _net;
        private int _sharesHeld;
        private int _sharesAssigned;
        private decimal _assignmentCost;
        private decimal _shareProceeds;
        private OpenOption? _open;
        private bool _closed;

        /// <summary>Applies <paramref name="leg"/>; returns why it cannot follow the legs so far, or null.</summary>
        public string? Apply(CycleLeg leg, bool first)
        {
            if (_closed)
            {
                return "A leg follows the end of the cycle.";
            }

            if (first != (leg.Kind == LegKind.SellCashSecuredPut))
            {
                return first
                    ? "A cycle starts with a cash-secured put."
                    : "A cycle has only one cash-secured put; roll it instead.";
            }

            return leg.Kind switch
            {
                LegKind.SellCashSecuredPut => Sell(leg, OptionRight.Put),
                LegKind.SellCoveredCall => SellCoveredCall(leg),
                LegKind.BuyToClose => BuyToClose(leg),
                LegKind.Roll => Roll(leg),
                LegKind.Expire => Expire(leg),
                LegKind.Assignment => Assign(leg),
                LegKind.CalledAway => CallAway(leg),
                LegKind.SharesSold => SellShares(leg),
                _ => "The leg's kind is not one a Wheel cycle has.",
            };
        }

        public CycleSummary Summary()
        {
            decimal? costBasis = _sharesAssigned > 0 ? (_assignmentCost - _net) / _sharesAssigned : null;

            decimal? breakeven = null;
            if (_sharesHeld > 0)
            {
                breakeven = costBasis;
            }
            else if (_open is { Right: OptionRight.Put } put)
            {
                breakeven = put.Strike - (_net / (put.Contracts * Shares));
            }

            decimal? realized = _closed ? _net + _shareProceeds - _assignmentCost : null;

            return new CycleSummary(_net, _sharesHeld, _sharesAssigned, _open, costBasis, breakeven, _closed, realized);
        }

        private string? Sell(CycleLeg leg, OptionRight right)
        {
            var contracts = leg.Contracts!.Value;
            _net += (leg.PremiumPerShare * Shares * contracts) - leg.Fees;
            _open = new OpenOption(right, leg.Strike!.Value, leg.Expiry!.Value, contracts, leg.PremiumPerShare);
            return null;
        }

        private string? SellCoveredCall(CycleLeg leg)
        {
            if (_open is not null)
            {
                return "A covered call is sold while another option is open.";
            }

            if (leg.Contracts!.Value * Shares > _sharesHeld)
            {
                return "A covered call covers more shares than the cycle holds.";
            }

            return Sell(leg, OptionRight.Call);
        }

        private string? BuyToClose(CycleLeg leg)
        {
            if (Settled(leg.Contracts, right: null, out var settled) is { } error)
            {
                return error;
            }

            _net -= (leg.BuyBackPerShare * Shares * settled) + leg.Fees;
            Close(settled);
            return null;
        }

        private string? Roll(CycleLeg leg)
        {
            if (Open(right: null, out var open) is { } error)
            {
                return error;
            }

            // One cycle holds one open option, so a roll moves every open contract.
            if (leg.Contracts != open.Contracts)
            {
                return "The leg's contracts do not match the open option's.";
            }

            _net += ((leg.PremiumPerShare - leg.BuyBackPerShare) * Shares * open.Contracts) - leg.Fees;
            _open = open with { Strike = leg.Strike!.Value, Expiry = leg.Expiry!.Value, PremiumPerShare = leg.PremiumPerShare };
            return null;
        }

        private string? Expire(CycleLeg leg)
        {
            if (Settled(leg.Contracts, right: null, out var settled) is { } error)
            {
                return error;
            }

            Close(settled);
            return null;
        }

        private string? Assign(CycleLeg leg)
        {
            if (Settled(leg.Contracts, OptionRight.Put, out var settled) is { } error)
            {
                return error;
            }

            var bought = settled * Shares;
            _sharesHeld += bought;
            _sharesAssigned += bought;
            _assignmentCost += _open!.Strike * bought;
            _net -= leg.Fees;
            Close(settled);
            return null;
        }

        private string? CallAway(CycleLeg leg)
        {
            if (Settled(leg.Contracts, OptionRight.Call, out var settled) is { } error)
            {
                return error;
            }

            var sold = settled * Shares;
            _sharesHeld -= sold;
            _shareProceeds += _open!.Strike * sold;
            _net -= leg.Fees;
            Close(settled);
            return null;
        }

        private string? SellShares(CycleLeg leg)
        {
            if (_sharesHeld == 0)
            {
                return "The cycle holds no shares to sell.";
            }

            if (_open is { Right: OptionRight.Call })
            {
                return "The shares are sold while a covered call is open; buy it back or let it expire first.";
            }

            if (_open is not null)
            {
                return "The shares are sold while part of the put is open; settle it first.";
            }

            _shareProceeds += leg.SalePricePerShare * _sharesHeld;
            _sharesHeld = 0;
            _net -= leg.Fees;
            _closed = true;
            return null;
        }

        private string? Open(OptionRight? right, out OpenOption open)
        {
            open = _open!;
            if (_open is null)
            {
                return "The leg needs an open option and none is open.";
            }

            return right is { } expected && _open.Right != expected ? "The leg settles the wrong kind of option." : null;
        }

        // The contracts a settling leg settles: the ones it names, or every open contract when it names none.
        private string? Settled(int? contracts, OptionRight? right, out int settled)
        {
            settled = 0;
            if (Open(right, out var open) is { } error)
            {
                return error;
            }

            settled = contracts ?? open.Contracts;
            return settled > open.Contracts ? "The leg settles more contracts than are open." : null;
        }

        // The settled contracts leave the option; what is left of it stays open on the same terms.
        private void Close(int settled)
        {
            var left = _open!.Contracts - settled;
            _open = left > 0 ? _open with { Contracts = left } : null;
            _closed = _sharesHeld == 0 && _open is null;
        }
    }
}
