using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.Positions;

// reference: REQUIREMENTS.md FR-9, FR-10;
/// <summary>Builds what the Positions tab shows of a cycle from its stored legs and the prices read for it.</summary>
public static class CycleViews
{
    /// <summary>The ordering every reader of a cycle's legs uses: fill time, then the order recorded.</summary>
    public static IReadOnlyList<Leg> Ordered(IEnumerable<Leg> legs) =>
        [.. legs.OrderBy(leg => leg.FilledAt).ThenBy(leg => leg.Id)];

    /// <summary>The legs that count, in order: every leg the user has not marked void.</summary>
    public static IReadOnlyList<Leg> Counted(IEnumerable<Leg> legs) => Ordered(legs.Where(leg => leg.VoidedAt is null));

    /// <summary>
    /// Stored legs, in the order they happened, as the inputs they were recorded from. An expiry, assignment or
    /// called away that settled every contract open before it reads back as settling every open contract, so it
    /// keeps following the option it settles when an earlier leg changes; one that settled part keeps its own count.
    /// </summary>
    public static IReadOnlyList<LegInput> ToInputs(IReadOnlyList<Leg> legs)
    {
        ArgumentNullException.ThrowIfNull(legs);
        var inputs = new List<LegInput>(legs.Count);
        var open = 0;
        foreach (var leg in legs)
        {
            ArgumentNullException.ThrowIfNull(leg, nameof(legs));
            int? settles = null;
            switch (leg.Kind)
            {
                case LegKind.SellCashSecuredPut or LegKind.SellCoveredCall or LegKind.Roll:
                    open = leg.Contracts;
                    break;
                case LegKind.BuyToClose:
                    open -= leg.Contracts;
                    break;
                case LegKind.Expire or LegKind.Assignment or LegKind.CalledAway:
                    settles = leg.Contracts < open ? leg.Contracts : null;
                    open -= Math.Min(leg.Contracts, open);
                    break;
                default:
                    break;
            }

            inputs.Add(ToInput(leg, settles));
        }

        return inputs;
    }

    private static LegInput ToInput(Leg leg, int? settles)
    {
        var sells = leg.Kind is LegKind.SellCashSecuredPut or LegKind.SellCoveredCall or LegKind.Roll;
        var buysBack = leg.Kind is LegKind.BuyToClose or LegKind.Roll;
        return new LegInput(
            leg.Kind,
            leg.FilledAt,
            leg.Fees,
            sells || buysBack ? leg.Contracts : settles,
            sells ? leg.Strike : null,
            sells ? leg.Expiry : null,
            sells ? leg.PremiumPerShare : null,
            buysBack ? leg.BuyBackPerShare : null,
            leg.Kind == LegKind.SharesSold ? leg.Strike : null);
    }

    /// <summary>
    /// The view of <paramref name="cycle"/>, whose <see cref="WheelCycle.Legs"/>, rule set and scan candidate are
    /// loaded, checked on <paramref name="asOf"/> against <paramref name="prices"/>.
    /// </summary>
    public static CycleView Build(WheelCycle cycle, CyclePrices prices, DateOnly asOf)
    {
        ArgumentNullException.ThrowIfNull(cycle);
        ArgumentNullException.ThrowIfNull(prices);
        var ruleSet = cycle.SavedRuleSet ?? throw new ArgumentException("The cycle's rule set is not loaded.", nameof(cycle));

        var legs = Counted(cycle.Legs);
        var sequence = LegSequence.Resolve(ToInputs(legs), focus: legs.Count - 1);
        var summary = sequence.Summary;
        var isVoid = cycle.VoidedAt is not null;
        var open = isVoid ? null : summary.OpenOption;
        var state = isVoid ? CycleState.Void : summary.IsClosed ? CycleState.Closed : CycleState.Open;
        var resolved = legs.Select((leg, i) => (Leg: leg, View: ToView(leg, sequence.Legs[i], legs)))
            .Concat(cycle.Legs.Where(leg => leg.VoidedAt is not null).Select(leg => (Leg: leg, View: ToVoidView(leg))));

        var link = cycle.ScanCandidate is { } candidate
            ? new ScanLinkView(candidate.Id, candidate.QuotedAt, candidate.UnderlyingPrice)
            : null;
        var shown = state == CycleState.Open ? WithEntry(prices, cycle.ScanCandidate) : CyclePrices.None;

        return new CycleView(
            cycle.Id,
            cycle.Underlying,
            state,
            cycle.OpenedAt,
            cycle.ClosedAt,
            RuleSetView.Of(ruleSet),
            link,
            summary.NetPremium,
            summary.SharesHeld,
            summary.CostBasis,
            summary.Breakeven,
            sequence.Legs.LastOrDefault(leg => leg.Right == OptionRight.Put && leg.Kind is LegKind.SellCashSecuredPut or LegKind.Roll)?.Strike,
            open is null
                ? null
                : new OpenOptionView(open.Right, open.Strike, open.Expiry, open.Contracts, open.PremiumPerShare, open.DaysToExpiry(asOf)),
            shown,
            open is null ? [] : Cutoffs(ruleSet.Rules.Cutoffs, open, asOf, shown),
            [.. resolved.OrderBy(x => x.Leg.FilledAt).ThenBy(x => x.Leg.Id).Select(x => x.View)],
            summary.IsClosed && !isVoid ? Realized(cycle, legs, sequence) : null,
            cycle.VoidedAt,
            cycle.VoidReason);
    }

    /// <summary>
    /// Whether a leg is an early assignment: an assignment or called away filled, New York time, before the expiry
    /// of the option it settled. It is accepted like any other (FR-8.6) and only marked.
    /// </summary>
    public static bool IsEarly(LegKind kind, DateTimeOffset filledAt, DateOnly expiry) =>
        kind is LegKind.Assignment or LegKind.CalledAway && MarketDate.Of(filledAt) < expiry;

    /// <summary>A revision as the API shows it.</summary>
    public static LegRevisionView ToView(LegRevision revision)
    {
        ArgumentNullException.ThrowIfNull(revision);
        return new LegRevisionView(
            revision.Id, revision.Change, revision.ChangedAt, revision.Reason, revision.Kind, revision.FilledAt, revision.Right,
            revision.Strike, revision.Expiry, revision.Contracts, revision.PremiumPerShare, revision.BuyBackPerShare, revision.Fees);
    }

    // A void leg is shown as it was stored: the terms it settled then, and the cash those terms move.
    private static LegView ToVoidView(Leg leg)
    {
        const int shares = WheelMath.SharesPerContract;
        var notional = leg.Strike * shares * leg.Contracts;
        var net = leg.Kind switch
        {
            LegKind.SellCashSecuredPut or LegKind.SellCoveredCall => (leg.PremiumPerShare * shares * leg.Contracts) - leg.Fees,
            LegKind.Roll => ((leg.PremiumPerShare - leg.BuyBackPerShare) * shares * leg.Contracts) - leg.Fees,
            LegKind.BuyToClose => -(leg.BuyBackPerShare * shares * leg.Contracts) - leg.Fees,
            LegKind.Assignment => -notional - leg.Fees,
            LegKind.CalledAway or LegKind.SharesSold => notional - leg.Fees,
            _ => -leg.Fees,
        };
        return new LegView(
            leg.Id, leg.Kind, leg.FilledAt, leg.Right, leg.Strike, leg.Expiry, leg.Contracts, leg.PremiumPerShare, leg.BuyBackPerShare,
            leg.Fees, net, leg.ReplacesLegId, leg.VoidedAt, leg.VoidReason, IsEarly(leg.Kind, leg.FilledAt, leg.Expiry));
    }

    private static CyclePrices WithEntry(CyclePrices prices, ScanCandidate? candidate) =>
        candidate is null
            ? prices
            : prices with { Entry = new PricePoint(candidate.UnderlyingPrice, candidate.Freshness, candidate.QuotedAt) };

    private static IReadOnlyList<CutoffView> Cutoffs(Cutoffs rules, OpenOption open, DateOnly asOf, CyclePrices prices)
    {
        var status = rules.Evaluate(open, asOf, prices.Underlying?.Value, prices.OptionBuyBack?.Value);
        return
        [
            .. status.Levels.Select(level => level.Kind switch
            {
                CutoffKind.RollAtDaysToExpiry => new CutoffView(
                    level.Kind, true, level.Level, open.DaysToExpiry(asOf), level.Hit, open.Expiry.AddDays(-rules.RollAtDaysToExpiry)),
                CutoffKind.StrikeTested => new CutoffView(
                    level.Kind, rules.RollWhenStrikeTested, level.Level, prices.Underlying?.Value, level.Hit, null),
                _ => new CutoffView(level.Kind, true, level.Level, prices.OptionBuyBack?.Value, level.Hit, null),
            }),
        ];
    }

    private static LegView ToView(Leg leg, ResolvedLeg resolved, IReadOnlyList<Leg> legs) =>
        new(
            leg.Id,
            leg.Kind,
            leg.FilledAt,
            resolved.Right,
            resolved.Strike,
            resolved.Expiry,
            resolved.Contracts,
            resolved.PremiumPerShare,
            resolved.BuyBackPerShare,
            resolved.Fees,
            resolved.Net,
            resolved.ReplacesIndex is { } index ? legs[index].Id : null,
            Early: IsEarly(leg.Kind, leg.FilledAt, resolved.Expiry));

    private static RealizedView Realized(WheelCycle cycle, IReadOnlyList<Leg> legs, ResolvedSequence sequence)
    {
        var put = sequence.Legs[0];
        var capital = WheelMath.Collateral(put.Strike, put.Contracts);
        var profit = sequence.Summary.RealizedProfit!.Value;
        var last = legs[^1];
        var days = MarketDate.Of(last.FilledAt).DayNumber - MarketDate.Of(cycle.OpenedAt).DayNumber;
        return new RealizedView(profit, capital, profit / capital, WheelMath.AnnualizedReturn(profit, capital, days), days, last.Kind);
    }
}
