using System.Globalization;
using MarqSpec.WheelStrategyDashboard.Core.Data;

namespace MarqSpec.WheelStrategyDashboard.Core.Backtest;

// reference: REQUIREMENTS.md FR-13, FR-14, D-10;

/// <summary>The settings the backtest's market data is loaded and priced with; a run stores them with its result (FR-14).</summary>
/// <param name="RiskFreeRate">The continuous annual rate the IVs are solved at, as a fraction: 0.04 is 4%.</param>
/// <param name="SpreadPercent">The bid-ask spread applied around each bar's close, in percent of the close (D-10).</param>
/// <param name="StrikeBandPercent">How far from the underlying's close a strike may be for its contract to be loaded and used from that session on, in percent.</param>
public sealed record BacktestDataSettings(decimal RiskFreeRate = 0.04m, decimal SpreadPercent = 5m, decimal StrikeBandPercent = 30m)
{
    /// <summary>The spread applied to an option whose bar closed at <paramref name="mid"/>.</summary>
    public decimal SpreadOf(decimal mid) => mid * SpreadPercent / 100m;

    /// <summary>The assumptions a run made on this data, in plain words, for its record (FR-14).</summary>
    public IReadOnlyList<string> Assumptions(int maxDaysToExpiry) =>
    [
        string.Create(CultureInfo.InvariantCulture,
            $"No historical option quotes: each bar's close is taken as mid, with a spread of {SpreadPercent:0.##}% of mid applied."),
        string.Create(CultureInfo.InvariantCulture,
            $"IV and delta are solved from each bar's close with European Black-Scholes at a {RiskFreeRate * 100m:0.##}% risk-free rate, with the cash dividends announced when it was loaded taken off the spot; a bar whose IV does not converge, or that had no trades, has none."),
        string.Create(CultureInfo.InvariantCulture,
            $"Each contract is used from {maxDaysToExpiry} days before expiry, from the first session its strike was within {StrikeBandPercent:0.##}% of the underlying's close on."),
        "Today's session is not used: its bar is not final until the market closes.",
        "Prices are unadjusted for splits, and a contract adjusted after a split is not loaded.",
    ];
}

/// <summary>What one ticker's cached history holds for a request.</summary>
/// <param name="Ticker">The underlying.</param>
/// <param name="DataFrom">The first session cached in the range; null when there is none.</param>
/// <param name="DataTo">The last session cached in the range; null when there is none.</param>
/// <param name="Sessions">The underlying's sessions in the range.</param>
/// <param name="OptionBars">The option bars in the range.</param>
/// <param name="UnknownBars">How many of them have no implied volatility.</param>
/// <param name="FromCache">True when the whole range was read from the cache, with no call to the provider.</param>
public sealed record BacktestTickerData(string Ticker, DateOnly? DataFrom, DateOnly? DataTo, int Sessions, int OptionBars,
    int UnknownBars, bool FromCache);

/// <summary>The cached history a backtest can run on, with its freshness and assumptions.</summary>
public sealed record BacktestData(IReadOnlyList<BacktestTickerData> Tickers, DataFreshness Freshness,
    IReadOnlyList<string> Assumptions)
{
    /// <summary>The first session any ticker has; null when none has any.</summary>
    public DateOnly? DataFrom => Tickers.Min(t => t.DataFrom);

    /// <summary>The last session any ticker has; null when none has any.</summary>
    public DateOnly? DataTo => Tickers.Max(t => t.DataTo);
}

/// <summary>What the cache holds for one ticker's request (<see cref="BacktestDataLoader.ReadAsync"/>), decided by the request alone.</summary>
/// <param name="Ticker">The underlying.</param>
/// <param name="Sessions">Its sessions in the range, in date order.</param>
/// <param name="OptionBars">The bars of each contract in scope, from the first session it was in the band, by date then contract.</param>
/// <param name="Dividends">Its cash dividends that go ex in the range, in date order.</param>
/// <param name="Freshness">The least live of the sessions and bars (FR-17); simulated when there are none.</param>
public sealed record BacktestHistory(string Ticker, IReadOnlyList<BacktestUnderlyingBar> Sessions,
    IReadOnlyList<BacktestOptionBar> OptionBars, IReadOnlyList<BacktestDividend> Dividends, DataFreshness Freshness);
