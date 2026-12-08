using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.Rules;

// reference: REQUIREMENTS.md FR-9, FR-11, Glossary (max profit, cutoff);
/// <summary>
/// A rule set's four exit levels, measured against the open option's own premium. The defaults are FR-11's.
/// They describe where each level sits and whether it has fired; nothing here says what to do about it.
/// </summary>
public sealed record Cutoffs
{
    /// <summary>X: the share of max profit (the premium) captured at which the profit-take fires, as a percentage (50 is 50%).</summary>
    public decimal ProfitTakePercent { get; init; } = 50m;

    /// <summary>N: the days to expiry at or below which the roll cutoff fires.</summary>
    public int RollAtDaysToExpiry { get; init; } = 21;

    /// <summary>Whether the cutoff that fires when the underlying reaches the strike is on.</summary>
    public bool RollWhenStrikeTested { get; init; } = true;

    /// <summary>M: the stop fires when the loss on the option exceeds M × the premium collected for it.</summary>
    public decimal StopLossMultiple { get; init; } = 2m;

    /// <summary>
    /// Where each cutoff sits for <paramref name="option"/> on <paramref name="asOf"/>, and which have fired.
    /// A price that is unknown is null, and the cutoffs that need it report an unknown hit rather than a guess.
    /// </summary>
    /// <param name="option">The short option the cycle holds open.</param>
    /// <param name="asOf">The date the levels are read on.</param>
    /// <param name="underlyingPrice">The underlying's current price, per share.</param>
    /// <param name="optionPrice">What buying the option back costs now, per share.</param>
    public CutoffStatus Evaluate(OpenOption option, DateOnly asOf, decimal? underlyingPrice, decimal? optionPrice)
    {
        ArgumentNullException.ThrowIfNull(option);

        return new CutoffStatus(
        [
            ProfitTake(option, optionPrice),
            RollAtDte(option, asOf),
            StrikeTested(option, underlyingPrice),
            StopLoss(option, optionPrice),
        ]);
    }

    /// <summary>Every way the cutoffs are inconsistent, each keyed by its camelCase field (<c>stopLossMultiple</c>).</summary>
    internal IEnumerable<(string Field, string Message)> Errors()
    {
        if (ProfitTakePercent <= 0m || ProfitTakePercent > 100m)
        {
            yield return ("profitTakePercent", "The profit-take must be above 0% and at most 100% of max profit.");
        }

        if (RollAtDaysToExpiry < 0)
        {
            yield return ("rollAtDaysToExpiry", "The roll days to expiry cannot be negative.");
        }

        if (StopLossMultiple <= 0m)
        {
            yield return ("stopLossMultiple", "The stop-loss multiple must be above 0.");
        }
    }

    private CutoffLevel ProfitTake(OpenOption option, decimal? optionPrice)
    {
        if (option.PremiumPerShare <= 0m)
        {
            return new CutoffLevel(CutoffKind.ProfitTake, null, null);
        }

        var level = option.PremiumPerShare * (1m - ProfitTakePercent / 100m);
        return new CutoffLevel(CutoffKind.ProfitTake, level, optionPrice is { } price ? (bool?)(price <= level) : null);
    }

    private CutoffLevel RollAtDte(OpenOption option, DateOnly asOf) =>
        new(CutoffKind.RollAtDaysToExpiry, RollAtDaysToExpiry, option.DaysToExpiry(asOf) <= RollAtDaysToExpiry);

    private CutoffLevel StrikeTested(OpenOption option, decimal? underlyingPrice)
    {
        if (!RollWhenStrikeTested)
        {
            return new CutoffLevel(CutoffKind.StrikeTested, null, false);
        }

        if (underlyingPrice is not { } price)
        {
            return new CutoffLevel(CutoffKind.StrikeTested, option.Strike, null);
        }

        var tested = option.Right switch
        {
            OptionRight.Put => price <= option.Strike,
            OptionRight.Call => price >= option.Strike,
            _ => throw new ArgumentOutOfRangeException(nameof(option), option.Right, "Unknown option right."),
        };
        return new CutoffLevel(CutoffKind.StrikeTested, option.Strike, tested);
    }

    private CutoffLevel StopLoss(OpenOption option, decimal? optionPrice)
    {
        if (option.PremiumPerShare <= 0m)
        {
            return new CutoffLevel(CutoffKind.StopLoss, null, null);
        }

        // The loss is the buy-back price less the premium, so it exceeds M × premium above premium × (1 + M).
        var level = option.PremiumPerShare * (1m + StopLossMultiple);
        return new CutoffLevel(CutoffKind.StopLoss, level, optionPrice is { } price ? (bool?)(price > level) : null);
    }
}
