namespace MarqSpec.WheelStrategyDashboard.Core.Rules;

/// <summary>One of a rule set's four exit levels (FR-11).</summary>
public enum CutoffKind
{
    /// <summary>The buy-back price has fallen to (100 − X)% of the premium: X% of max profit is captured. Its level is an option price per share.</summary>
    ProfitTake,

    /// <summary>The option is N or fewer days from expiry. Its level is a number of days.</summary>
    RollAtDaysToExpiry,

    /// <summary>The underlying has reached the strike: at or below a put's, at or above a call's. Its level is an underlying price.</summary>
    StrikeTested,

    /// <summary>The loss on the option exceeds M × the premium collected for it. Its level is an option price per share.</summary>
    StopLoss,
}
