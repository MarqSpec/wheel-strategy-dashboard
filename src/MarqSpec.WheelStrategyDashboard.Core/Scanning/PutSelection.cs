using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.Scanning;

/// <summary>One put of a chain as the scan reads it. A value the vendor did not give is null (FR-17).</summary>
/// <param name="Symbol">The OCC contract symbol.</param>
/// <param name="Strike">The strike, per share.</param>
/// <param name="Expiry">The expiry date.</param>
/// <param name="Bid">Best bid, per share.</param>
/// <param name="Ask">Best ask, per share.</param>
/// <param name="Delta">The put's delta, negative as the vendor gives it.</param>
/// <param name="OpenInterest">Contracts open at the end of the previous session.</param>
/// <param name="Volume">Contracts traded in the latest session.</param>
/// <param name="QuotedAt">The quote's as-of time, UTC.</param>
public sealed record PutQuote(
    string Symbol,
    decimal Strike,
    DateOnly Expiry,
    decimal? Bid,
    decimal? Ask,
    decimal? Delta,
    long? OpenInterest,
    long? Volume,
    DateTimeOffset QuotedAt);

/// <summary>The put chosen for one ticker and every figure it was chosen on (FR-3).</summary>
/// <param name="Put">The put.</param>
/// <param name="DaysToExpiry">Calendar days from the scan's New York date to expiry.</param>
/// <param name="PremiumPerShare">The mid of bid and ask, the premium the return is projected from.</param>
/// <param name="SpreadPercent">The bid-ask spread as a percentage of mid (10 is 10%).</param>
/// <param name="Collateral">The cash one contract secures: 100 × strike.</param>
/// <param name="ProjectedAnnualizedReturn">Premium ÷ collateral × 365 ÷ DTE, as a fraction, before fees.</param>
public sealed record PutChoice(
    PutQuote Put,
    int DaysToExpiry,
    decimal PremiumPerShare,
    decimal SpreadPercent,
    decimal Collateral,
    decimal ProjectedAnnualizedReturn);

// reference: REQUIREMENTS.md FR-2 (D-4), FR-3;
/// <summary>Chooses the best cash-secured put of one ticker under the entry rules and the cash available.</summary>
public static class PutSelection
{
    /// <summary>
    /// The put with the highest projected annualized return among those that meet every entry rule and whose
    /// collateral fits the cash (100 × strike ≤ cash, so an exact fit counts); null when none does. A tie goes to
    /// the larger open interest, then the nearer expiry, then the lower strike, then the symbol, so the same chain
    /// always gives the same pick.
    /// </summary>
    public static PutChoice? Best(IEnumerable<PutQuote> puts, DateOnly asOf, decimal cash, EntryRules rules)
    {
        ArgumentNullException.ThrowIfNull(puts);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentOutOfRangeException.ThrowIfNegative(cash);

        return puts
            .Select(put => Choice(put, asOf, cash, rules))
            .OfType<PutChoice>()
            .OrderByDescending(c => c.ProjectedAnnualizedReturn)
            .ThenByDescending(c => c.Put.OpenInterest)
            .ThenBy(c => c.Put.Expiry)
            .ThenBy(c => c.Put.Strike)
            .ThenBy(c => c.Put.Symbol, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private static PutChoice? Choice(PutQuote put, DateOnly asOf, decimal cash, EntryRules rules)
    {
        if (put.Strike <= 0m || !WheelMath.FitsBudget(put.Strike, 1, cash))
        {
            return null;
        }

        var dte = put.Expiry.DayNumber - asOf.DayNumber;
        var openInterest = put.OpenInterest is { } oi ? (int)Math.Min(oi, int.MaxValue) : (int?)null;
        if (!rules.Check(new EntryCandidate(dte, put.Delta, openInterest, put.Bid, put.Ask)).Passes)
        {
            return null;
        }

        // Passing the spread rule means the quote has a positive mid.
        var mid = WheelMath.Mid(put.Bid, put.Ask)!.Value;
        var spread = WheelMath.SpreadPercent(put.Bid, put.Ask)!.Value;
        var collateral = WheelMath.Collateral(put.Strike, 1);
        var annualized = WheelMath.CashSecuredPutAnnualizedReturn(mid, put.Strike, 1, dte, fees: 0m);
        return annualized is { } rate ? new PutChoice(put, dte, mid, spread, collateral, rate) : null;
    }
}
