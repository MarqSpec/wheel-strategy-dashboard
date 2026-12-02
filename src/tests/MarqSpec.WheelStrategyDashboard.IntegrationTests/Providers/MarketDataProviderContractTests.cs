using System.Collections;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Alpaca;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Providers;

/// <summary>The contract against the synthetic market, on every pull request (FR-16 acceptance).</summary>
[Trait("Deployment", "None")]
public sealed class SyntheticMarketDataProviderContractTests : MarketDataProviderContract
{
    public SyntheticMarketDataProviderContractTests()
        : base([new("SyntheticMarket:Seed", "20261129")])
    {
    }

    protected override Type ExpectedProviderType => typeof(SyntheticMarketDataProvider);

    protected override string ExpectedSource => SyntheticMarketDataProvider.SourceName;

    protected override IReadOnlyCollection<Freshness> AllowedFreshness => [Freshness.Simulated];

    protected override Ticker ProbeTicker => Ticker.Parse("ACME");
}

/// <summary>
/// The same contract against the live Alpaca API. It runs only where <c>Alpaca__KeyId</c> and
/// <c>Alpaca__SecretKey</c> are set in the environment (a paper-account key); otherwise every test is reported as
/// Skipped, with that reason. No CI job sets them. It reads public market data for one liquid ETF and writes
/// nothing.
/// </summary>
[Trait("Deployment", "Alpaca")]
[RequiresEnvironment(
    "No Alpaca key: set Alpaca__KeyId and Alpaca__SecretKey (a paper-account key) to run the Alpaca contract suite.",
    "Alpaca__KeyId",
    "Alpaca__SecretKey")]
public sealed class AlpacaMarketDataProviderContractTests : MarketDataProviderContract
{
    private static readonly Dictionary<string, string?> Settings = AlpacaSettingsFromEnvironment();

    public AlpacaMarketDataProviderContractTests()
        : base(Settings)
    {
    }

    protected override Type ExpectedProviderType => typeof(AlpacaMarketDataProvider);

    protected override string ExpectedSource => AlpacaMarketDataProvider.SourceName;

    protected override IReadOnlyCollection<Freshness> AllowedFreshness => [Freshness.Live, Freshness.Delayed];

    protected override Ticker ProbeTicker => Ticker.Parse("SPY");

    // Every Alpaca__* variable, so a run can point at another host or feed; values are never printed.
    private static Dictionary<string, string?> AlpacaSettingsFromEnvironment() =>
        Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .Select(e => (Key: (string)e.Key, Value: e.Value as string))
            .Where(e => e.Key.StartsWith("Alpaca__", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(e.Value))
            .ToDictionary(e => e.Key.Replace("__", ":", StringComparison.Ordinal), e => e.Value, StringComparer.OrdinalIgnoreCase);
}
