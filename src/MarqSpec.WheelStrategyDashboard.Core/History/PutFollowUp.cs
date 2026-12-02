using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.History;

/// <summary>One trading day of a followed put.</summary>
/// <param name="Date">The New York trading date.</param>
/// <param name="Close">The underlying's close.</param>
/// <param name="OptionClose">The put's own close, per share; null on a day it did not trade.</param>
public sealed record PathDay(DateOnly Date, decimal Close, decimal? OptionClose);

/// <summary>A put a scan showed, as it was shown the first time, with its path after.</summary>
/// <param name="Underlying">The underlying's ticker.</param>
/// <param name="Strike">The put's strike.</param>
/// <param name="Expiry">The put's expiry.</param>
/// <param name="EnteredOn">The New York date of the first scan that showed it.</param>
/// <param name="DeltaAtEntry">The put's delta then, as the vendor gave it (negative); null when none was known.</param>
/// <param name="PremiumPerShare">The premium it was priced at then: its max profit.</param>
/// <param name="Cutoffs">The cutoffs of the rule set that scan chose it under.</param>
/// <param name="Days">Its path from the provider, oldest first; empty when none was read.</param>
/// <param name="Freshness">Whether that path was live, delayed or simulated.</param>
public sealed record FollowedPut(
    string Underlying,
    decimal Strike,
    DateOnly Expiry,
    DateOnly EnteredOn,
    decimal? DeltaAtEntry,
    decimal PremiumPerShare,
    Cutoffs Cutoffs,
    IReadOnlyList<PathDay> Days,
    DataFreshness Freshness);

/// <summary>How a followed put ended, had it been held as the scan showed it.</summary>
public enum PutOutcome
{
    /// <summary>The path holds no close near expiry, so the end is not known.</summary>
    Unknown,

    /// <summary>It reached expiry with the underlying at or above the strike.</summary>
    ExpiredWorthless,

    /// <summary>It reached expiry with the underlying below the strike, so it would have been assigned.</summary>
    Assigned,

    /// <summary>A price cutoff (profit-take, strike tested or stop) fired before expiry.</summary>
    CutoffFirst,
}

/// <summary>When one cutoff first fired on a followed put, and what the underlying did after.</summary>
/// <param name="Kind">The cutoff.</param>
/// <param name="FiredOn">The first trading day before expiry its level was reached at the close.</param>
/// <param name="PriceChangeAfter">
/// The underlying's change from that close to the close the given number of trading days later, as a fraction
/// (0.012 is +1.2%); null when the path does not reach that far.
/// </param>
public sealed record CutoffFiring(CutoffKind Kind, DateOnly FiredOn, decimal? PriceChangeAfter);

/// <summary>A followed put's end and every cutoff that fired on the way.</summary>
/// <param name="HeldToExpiry">Assigned or expired worthless had it been held to expiry; unknown with no close near expiry.</param>
/// <param name="Outcome">The first of a price cutoff and expiry: <see cref="PutOutcome.CutoffFirst"/> when a price cutoff came first.</param>
/// <param name="FirstCutoff">The price cutoff that fired first, with <see cref="PutOutcome.CutoffFirst"/>; else null.</param>
/// <param name="Firings">Each cutoff that fired before expiry, in <see cref="CutoffKind"/> order.</param>
/// <param name="Measured">
/// The cutoffs this put counts toward in each cutoff's hit rate, in <see cref="CutoffKind"/> order: every one that
/// fired, and, when the path reaches expiry, every one its rule set uses whose level the path gave a price for on at
/// least one day. The profit-take and the stop need the put's own close, so a put that never traded is not measured
/// on them. A path that ends before expiry is measured on none: its cutoffs could still have fired after it, so
/// counting only what fired would push each hit rate toward 100%.
/// </param>
public sealed record PutFollowUpResult(
    PutOutcome HeldToExpiry,
    PutOutcome Outcome,
    CutoffKind? FirstCutoff,
    IReadOnlyList<CutoffFiring> Firings,
    IReadOnlyList<CutoffKind> Measured);

// reference: REQUIREMENTS.md FR-12;
/// <summary>
/// Follows one scanned put from the day after it was first shown to the day before its expiry under its rule set's
/// cutoffs, on daily
/// closes: the underlying's close for strike tested, the put's own close as its buy-back price for the profit-take
/// and the stop. A day the put did not trade leaves those two unknown that day. Assignment is read from the last
/// close on or before expiry: below the strike is assigned. What it reports says what the path did, never what to do.
/// </summary>
public static class PutFollowUp
{
    /// <summary>How far before expiry the last close may be and still stand for the close at expiry (a holiday).</summary>
    public const int ExpiryCloseDays = 4;

    // Roll at N DTE fires on a known date for every put held that long, so it is not a price cutoff that can come first.
    private static readonly CutoffKind[] PriceCutoffs = [CutoffKind.ProfitTake, CutoffKind.StrikeTested, CutoffKind.StopLoss];

    /// <summary>
    /// Follows <paramref name="put"/>; a firing's price change is measured over <paramref name="followingDays"/>
    /// trading days.
    /// </summary>
    public static PutFollowUpResult Of(FollowedPut put, int followingDays)
    {
        ArgumentNullException.ThrowIfNull(put);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(followingDays);

        var option = new OpenOption(OptionRight.Put, put.Strike, put.Expiry, 1, put.PremiumPerShare);
        var days = put.Days.OrderBy(d => d.Date).ToList();
        var fired = new Dictionary<CutoffKind, int>();
        var known = new HashSet<CutoffKind>();
        for (var i = 0; i < days.Count; i++)
        {
            var day = days[i];
            if (day.Date <= put.EnteredOn || day.Date >= put.Expiry)
            {
                continue;
            }

            var status = put.Cutoffs.Evaluate(option, day.Date, day.Close, day.OptionClose);
            foreach (var level in status.Levels)
            {
                // A cutoff the rule set does not use has no level; one whose price is unknown that day has no hit.
                if (level.Level is not null && level.Hit is not null)
                {
                    known.Add(level.Kind);
                }

                if (level.Hit == true)
                {
                    fired.TryAdd(level.Kind, i);
                }
            }
        }

        var firings = fired
            .OrderBy(f => f.Key)
            .Select(f => new CutoffFiring(f.Key, days[f.Value].Date, ChangeAfter(days, f.Value, followingDays)))
            .ToList();

        var expiryClose = days.LastOrDefault(d => d.Date <= put.Expiry && d.Date >= put.Expiry.AddDays(-ExpiryCloseDays));
        var held = expiryClose is null
            ? PutOutcome.Unknown
            : expiryClose.Close < put.Strike ? PutOutcome.Assigned : PutOutcome.ExpiredWorthless;

        var first = firings
            .Where(f => PriceCutoffs.Contains(f.Kind))
            .OrderBy(f => f.FiredOn)
            .ThenBy(f => f.Kind)
            .FirstOrDefault();

        // Only a path that reaches expiry is measured: one that stops early could still have fired after it, and counting
        // only what fired would add to a hit rate's numerator and base together.
        IReadOnlyList<CutoffKind> measured = held == PutOutcome.Unknown
            ? []
            : [.. Enum.GetValues<CutoffKind>().Where(kind => fired.ContainsKey(kind) || known.Contains(kind))];

        return first is null
            ? new PutFollowUpResult(held, held, null, firings, measured)
            : new PutFollowUpResult(held, PutOutcome.CutoffFirst, first.Kind, firings, measured);
    }

    private static decimal? ChangeAfter(List<PathDay> days, int index, int followingDays)
    {
        var later = index + followingDays;
        if (later >= days.Count || days[index].Close <= 0m)
        {
            return null;
        }

        return (days[later].Close / days[index].Close) - 1m;
    }
}
