using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.Data;

// reference: REQUIREMENTS.md FR-13, D-10;
// The backtest's cache of historical market data: read from the provider once per ticker and date range, and read
// back from here by every later run (FR-13.1). Prices are unadjusted, as the provider gives them.

/// <summary>One session of an underlying the backtest has loaded.</summary>
public sealed class BacktestUnderlyingBar
{
    /// <summary>The bar's key.</summary>
    public long Id { get; init; }

    /// <summary>The underlying's ticker.</summary>
    public required string Underlying { get; init; }

    /// <summary>The session.</summary>
    public DateOnly Date { get; init; }

    /// <summary>The session's open.</summary>
    public decimal Open { get; init; }

    /// <summary>The session's high.</summary>
    public decimal High { get; init; }

    /// <summary>The session's low.</summary>
    public decimal Low { get; init; }

    /// <summary>The session's close.</summary>
    public decimal Close { get; init; }

    /// <summary>Whether the bar was live, delayed or simulated (FR-17).</summary>
    public DataFreshness Freshness { get; init; }

    /// <summary>The provider that served the bar: <c>synthetic</c>, or <c>alpaca:</c> and the stock and option feeds.</summary>
    public required string Feed { get; init; }
}

/// <summary>
/// One session of an option contract the backtest has asked for, with the implied volatility and delta solved
/// from its close (FR-13.4, FR-13.5). A session with no trade is stored so it is not asked for again, and its IV stays null.
/// </summary>
public sealed class BacktestOptionBar
{
    /// <summary>The bar's key.</summary>
    public long Id { get; init; }

    /// <summary>The underlying's ticker.</summary>
    public required string Underlying { get; init; }

    /// <summary>The contract's expiration date.</summary>
    public DateOnly Expiry { get; init; }

    /// <summary>Put or call.</summary>
    public OptionRight Right { get; init; }

    /// <summary>The contract's strike.</summary>
    public decimal Strike { get; init; }

    /// <summary>The session.</summary>
    public DateOnly Date { get; init; }

    /// <summary>The closing trade price per share, taken as mid (no historical quotes, D-10).</summary>
    public decimal Close { get; set; }

    /// <summary>Contracts traded in the session.</summary>
    public long Volume { get; set; }

    /// <summary>Trades in the session.</summary>
    public long TradeCount { get; set; }

    /// <summary>The underlying's close the same session, which the IV was solved against.</summary>
    public decimal UnderlyingClose { get; set; }

    /// <summary>
    /// The continuous annual risk-free rate the IV was solved at, as a fraction: a request at another rate reads none of
    /// these bars. Null when History or the scanner stored the bar and no IV was solved, so a backtest at any rate,
    /// 0 included, solves the bar again rather than read it.
    /// </summary>
    public decimal? RiskFreeRate { get; set; }

    /// <summary>Implied volatility, as a fraction; null when it did not converge or the bar had no trades.</summary>
    public decimal? ImpliedVolatility { get; set; }

    /// <summary>Delta at <see cref="ImpliedVolatility"/>, negative for a put; null with it.</summary>
    public decimal? Delta { get; set; }

    /// <summary>Whether the bar was live, delayed or simulated (FR-17).</summary>
    public DataFreshness Freshness { get; set; }

    /// <summary>The provider that served the bar: <c>synthetic</c>, or <c>alpaca:</c> and the stock and option feeds.</summary>
    public required string Feed { get; set; }

    /// <summary>True when the session had no trade. The row only records that the day was already read, so a later gap does not ask again.</summary>
    public bool NoTrade { get; set; }
}

/// <summary>A cash dividend of an underlying the backtest has loaded, for the feed that reported it.</summary>
public sealed class BacktestDividend
{
    /// <summary>The dividend's key.</summary>
    public long Id { get; init; }

    /// <summary>The underlying's ticker.</summary>
    public required string Underlying { get; init; }

    /// <summary>The first session the shares trade without it.</summary>
    public DateOnly ExDate { get; init; }

    /// <summary>Cash per share; a special dividend counts too.</summary>
    public decimal Cash { get; init; }

    /// <summary>The provider that reported it: <c>synthetic</c>, or <c>alpaca:</c> and the stock and option feeds. Another feed is a different dividend.</summary>
    public required string Feed { get; init; }
}

/// <summary>
/// One load of one ticker's history into the cache: which sessions it covers and with which settings, so a later
/// request inside a range already loaded with the same or wider settings reads the cache and calls no provider. A load
/// is one contiguous range loaded for one feed: a later request fetches only the dates no matching load covers
/// and merges them into that range.
/// </summary>
public sealed class BacktestDataLoad
{
    /// <summary>The load's key.</summary>
    public long Id { get; init; }

    /// <summary>The underlying's ticker.</summary>
    public required string Underlying { get; init; }

    /// <summary>The first session the load covers.</summary>
    public DateOnly FirstDate { get; init; }

    /// <summary>The last session the load covers.</summary>
    public DateOnly LastDate { get; init; }

    /// <summary>The longest days to expiry of the contracts loaded: each one's bars start that many days before it expires.</summary>
    public int MaxDaysToExpiry { get; init; }

    /// <summary>How far from the underlying's close a strike could be, at some session in its contract's days, and still be loaded, in percent of the close.</summary>
    public decimal StrikeBandPercent { get; init; }

    /// <summary>
    /// The risk-free rate the IVs were solved at, as a fraction. Null on a sessions-only load, which History and the
    /// scanner write with 0 days to expiry and a 0 band: it covers the underlying's sessions and no options, so no
    /// backtest matches it.
    /// </summary>
    public decimal? RiskFreeRate { get; init; }

    /// <summary>The provider that served the load: <c>synthetic</c>, or <c>alpaca:</c> and the stock and option feeds. Another feed is not a match.</summary>
    public required string Feed { get; init; }

    /// <summary>When the load ran (UTC).</summary>
    public DateTimeOffset LoadedAt { get; init; }

    /// <summary>The least live of the values loaded (FR-17).</summary>
    public DataFreshness Freshness { get; init; }

    /// <summary>How many contracts' bars were read.</summary>
    public int ContractCount { get; init; }

    /// <summary>How many option bars were stored.</summary>
    public int OptionBarCount { get; init; }

    /// <summary>How many of those bars have no implied volatility.</summary>
    public int UnknownCount { get; init; }
}
