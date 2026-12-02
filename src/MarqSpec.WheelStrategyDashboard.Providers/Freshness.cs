namespace MarqSpec.WheelStrategyDashboard.Providers;

/// <summary>How current a market value is (FR-17). Shown on every value that is not <see cref="Live"/>.</summary>
public enum Freshness
{
    /// <summary>Current vendor data.</summary>
    Live,

    /// <summary>Vendor data published late, such as Alpaca's free <c>indicative</c> options feed.</summary>
    Delayed,

    /// <summary>The synthetic market (UC-5).</summary>
    Simulated,
}
