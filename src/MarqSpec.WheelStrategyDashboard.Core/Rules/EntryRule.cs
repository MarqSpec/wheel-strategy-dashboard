namespace MarqSpec.WheelStrategyDashboard.Core.Rules;

/// <summary>One of a rule set's entry rules, named when an option fails it.</summary>
public enum EntryRule
{
    /// <summary>Days to expiry within the DTE range.</summary>
    DaysToExpiry,

    /// <summary>Absolute delta within the delta range; a missing delta fails it.</summary>
    Delta,

    /// <summary>Open interest at least the minimum; a missing open interest fails it.</summary>
    OpenInterest,

    /// <summary>Spread % at most the maximum; a missing or crossed quote fails it.</summary>
    Spread,
}
