namespace MarqSpec.WheelStrategyDashboard.Providers.Synthetic;

/// <summary>
/// The synthetic market (UC-5), bound from the <c>SyntheticMarket</c> configuration section
/// (<c>SyntheticMarket__Seed</c>). The same seed gives the same market (NFR-5).
/// </summary>
public sealed class SyntheticMarketOptions
{
    public const string SectionName = "SyntheticMarket";

    /// <summary>Seeds every price, quote and dividend of the synthetic market. Default 20261129.</summary>
    public int Seed { get; set; } = 20261129;
}
