using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.Rules;

// reference: REQUIREMENTS.md FR-3, FR-11;
/// <summary>
/// The rules an option must meet to be sold, for the put and the covered call alike. Every range is inclusive at
/// both ends. The defaults are FR-3's.
/// </summary>
public sealed record EntryRules
{
    /// <summary>Fewest days to expiry.</summary>
    public int MinDaysToExpiry { get; init; } = 30;

    /// <summary>Most days to expiry.</summary>
    public int MaxDaysToExpiry { get; init; } = 45;

    /// <summary>Lowest absolute delta.</summary>
    public decimal MinDelta { get; init; } = 0.20m;

    /// <summary>Highest absolute delta.</summary>
    public decimal MaxDelta { get; init; } = 0.30m;

    /// <summary>Least open interest, in contracts.</summary>
    public int MinOpenInterest { get; init; } = 100;

    /// <summary>Widest bid-ask spread, as a percentage of mid (10 is 10%).</summary>
    public decimal MaxSpreadPercent { get; init; } = 10m;

    /// <summary>Checks one option against every entry rule and names each one it fails.</summary>
    public EntryCheck Check(EntryCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        var failed = new List<EntryRule>();

        if (candidate.DaysToExpiry < MinDaysToExpiry || candidate.DaysToExpiry > MaxDaysToExpiry)
        {
            failed.Add(EntryRule.DaysToExpiry);
        }

        if (candidate.Delta is not { } delta || Math.Abs(delta) < MinDelta || Math.Abs(delta) > MaxDelta)
        {
            failed.Add(EntryRule.Delta);
        }

        if (candidate.OpenInterest is not { } openInterest || openInterest < MinOpenInterest)
        {
            failed.Add(EntryRule.OpenInterest);
        }

        if (WheelMath.SpreadPercent(candidate.Bid, candidate.Ask) is not { } spread || spread > MaxSpreadPercent)
        {
            failed.Add(EntryRule.Spread);
        }

        return new EntryCheck(failed);
    }

    /// <summary>Every way the entry rules are inconsistent, each keyed by its camelCase field (<c>minDelta</c>).</summary>
    internal IEnumerable<(string Field, string Message)> Errors()
    {
        if (MinDaysToExpiry < 0)
        {
            yield return ("minDaysToExpiry", "The minimum days to expiry cannot be negative.");
        }

        if (MinDaysToExpiry > MaxDaysToExpiry)
        {
            yield return ("maxDaysToExpiry", "The minimum days to expiry cannot exceed the maximum.");
        }

        if (MinDelta <= 0m || MaxDelta > 1m)
        {
            yield return (MinDelta <= 0m ? "minDelta" : "maxDelta", "The delta range must lie above 0 and at most 1.");
        }

        if (MinDelta > MaxDelta)
        {
            yield return ("maxDelta", "The minimum delta cannot exceed the maximum.");
        }

        if (MinOpenInterest < 0)
        {
            yield return ("minOpenInterest", "The minimum open interest cannot be negative.");
        }

        if (MaxSpreadPercent < 0m)
        {
            yield return ("maxSpreadPercent", "The maximum spread cannot be negative.");
        }
    }
}
