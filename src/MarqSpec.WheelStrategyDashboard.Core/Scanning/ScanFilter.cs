using MarqSpec.WheelStrategyDashboard.Core.Rules;

namespace MarqSpec.WheelStrategyDashboard.Core.Scanning;

// reference: REQUIREMENTS.md FR-2, FR-3, FR-6 (D-4, D-7);
/// <summary>
/// The one document a scan is asked with (D-7): the cash to fit, an optional share-price range and the rule set
/// whose entry rules choose each put, with any of those rules overridden. The future LLM filter (UC-6) produces this
/// document and nothing else. Its schema is <c>scan-filter.v1.schema.json</c>; <see cref="ScanFilterDocument"/>
/// reads and writes it.
/// </summary>
public sealed record ScanFilter
{
    /// <summary>The document version this build reads.</summary>
    public const int CurrentVersion = 1;

    /// <summary>The document's version; always <see cref="CurrentVersion"/>.</summary>
    public required int Version { get; init; }

    /// <summary>The cash available to secure one put: a ticker is listed only when 100 × strike ≤ cash (D-4).</summary>
    public required decimal Cash { get; init; }

    /// <summary>The lowest share price listed, inclusive; none when omitted.</summary>
    public decimal? MinSharePrice { get; init; }

    /// <summary>The highest share price listed, inclusive; none when omitted.</summary>
    public decimal? MaxSharePrice { get; init; }

    /// <summary>The saved rule set whose entry rules apply; the default rule set when omitted.</summary>
    public long? RuleSetId { get; init; }

    /// <summary>Entry rules that replace the rule set's own for this scan; each one omitted keeps the rule set's.</summary>
    public EntryOverrides? Entry { get; init; }

    /// <summary>Whether a share price lies in the filter's range, both ends included.</summary>
    public bool AllowsSharePrice(decimal price) =>
        (MinSharePrice is not { } min || price >= min) && (MaxSharePrice is not { } max || price <= max);
}

/// <summary>
/// Entry rules a <see cref="ScanFilter"/> sets for one scan, over the rule set's (FR-3: all configurable). Each is
/// the <see cref="EntryRules"/> rule of the same name.
/// </summary>
public sealed record EntryOverrides
{
    public int? MinDaysToExpiry { get; init; }

    public int? MaxDaysToExpiry { get; init; }

    public decimal? MinDelta { get; init; }

    public decimal? MaxDelta { get; init; }

    public int? MinOpenInterest { get; init; }

    public decimal? MaxSpreadPercent { get; init; }

    /// <summary>The rule set's entry rules with these overrides in place.</summary>
    public EntryRules ApplyTo(EntryRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return rules with
        {
            MinDaysToExpiry = MinDaysToExpiry ?? rules.MinDaysToExpiry,
            MaxDaysToExpiry = MaxDaysToExpiry ?? rules.MaxDaysToExpiry,
            MinDelta = MinDelta ?? rules.MinDelta,
            MaxDelta = MaxDelta ?? rules.MaxDelta,
            MinOpenInterest = MinOpenInterest ?? rules.MinOpenInterest,
            MaxSpreadPercent = MaxSpreadPercent ?? rules.MaxSpreadPercent,
        };
    }

    /// <summary>Every way the merged rules are inconsistent, as a sentence each; empty when they are valid.</summary>
    public IReadOnlyList<string> Validate(EntryRules rules) => [.. ApplyTo(rules).Errors().Select(e => e.Message)];
}
