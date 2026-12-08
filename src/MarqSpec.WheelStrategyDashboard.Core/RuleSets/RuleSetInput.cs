using MarqSpec.WheelStrategyDashboard.Core.Rules;

namespace MarqSpec.WheelStrategyDashboard.Core.RuleSets;

// reference: REQUIREMENTS.md FR-26;
/// <summary>A rule set as the user saves it: its name and its rules.</summary>
/// <param name="Name">The name; trimmed, 1 to <see cref="MaxNameLength"/> characters.</param>
/// <param name="Rules">The entry rules and the four cutoffs.</param>
public sealed record RuleSetInput(string Name, RuleSet Rules)
{
    /// <summary>The longest name.</summary>
    public const int MaxNameLength = 100;

    /// <summary>The most days to expiry a rule names: three years, the longest range one backtest covers.</summary>
    public const int MaxDays = 1095;

    /// <summary>The most open interest a rule can ask for, in contracts.</summary>
    public const int MaxOpenInterest = 1_000_000;

    /// <summary>The widest spread a rule can allow, as a percentage of mid.</summary>
    public const decimal MaxSpreadPercent = 1000m;

    /// <summary>The largest stop-loss multiple.</summary>
    public const decimal MaxStopLossMultiple = 100m;

    /// <summary>The most decimal places a stored figure keeps (NFR-4).</summary>
    public const int MaxDecimals = 6;

    /// <summary>
    /// Every field the rule set is refused on, keyed by its camelCase path (<c>name</c>,
    /// <c>rules.entry.minDelta</c>), with why: the rule model's own bounds (FR-11) and the ceilings a stored rule set
    /// is held to. Empty when it can be saved.
    /// </summary>
    public IReadOnlyDictionary<string, string[]> Errors()
    {
        var errors = new List<(string Field, string Message)>();
        var name = Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            errors.Add(("name", "Enter a name."));
        }
        else if (name.Length > MaxNameLength)
        {
            errors.Add(("name", $"A name is at most {MaxNameLength} characters."));
        }

        if (Rules is null)
        {
            errors.Add(("rules", "A rule set needs its entry rules and its cutoffs."));
        }
        else
        {
            errors.AddRange(Rules.FieldErrors().Select(e => ("rules." + e.Field, e.Message)));
            if (Rules is { Entry: { } entry, Cutoffs: { } cutoffs })
            {
                errors.AddRange(Ceilings(entry, cutoffs));
            }
        }

        return errors
            .GroupBy(e => e.Field, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Message).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
    }

    private static IEnumerable<(string Field, string Message)> Ceilings(EntryRules entry, Cutoffs cutoffs)
    {
        if (entry.MaxDaysToExpiry > MaxDays)
        {
            yield return ("rules.entry.maxDaysToExpiry", $"The days to expiry are at most {MaxDays}.");
        }

        if (entry.MinDaysToExpiry > MaxDays)
        {
            yield return ("rules.entry.minDaysToExpiry", $"The days to expiry are at most {MaxDays}.");
        }

        if (cutoffs.RollAtDaysToExpiry > MaxDays)
        {
            yield return ("rules.cutoffs.rollAtDaysToExpiry", $"The days to expiry are at most {MaxDays}.");
        }

        if (entry.MinOpenInterest > MaxOpenInterest)
        {
            yield return ("rules.entry.minOpenInterest", "The minimum open interest is at most 1,000,000.");
        }

        if (entry.MaxSpreadPercent > MaxSpreadPercent)
        {
            yield return ("rules.entry.maxSpreadPercent", "The maximum spread is at most 1000% of mid.");
        }

        if (cutoffs.StopLossMultiple > MaxStopLossMultiple)
        {
            yield return ("rules.cutoffs.stopLossMultiple", "The stop-loss multiple is at most 100.");
        }

        foreach (var (field, value) in new[]
        {
            ("rules.entry.minDelta", entry.MinDelta),
            ("rules.entry.maxDelta", entry.MaxDelta),
            ("rules.entry.maxSpreadPercent", entry.MaxSpreadPercent),
            ("rules.cutoffs.profitTakePercent", cutoffs.ProfitTakePercent),
            ("rules.cutoffs.stopLossMultiple", cutoffs.StopLossMultiple),
        })
        {
            if (decimal.Round(value, MaxDecimals) != value)
            {
                yield return (field, $"A figure keeps at most {MaxDecimals} decimal places.");
            }
        }
    }
}
