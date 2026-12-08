namespace MarqSpec.WheelStrategyDashboard.Providers;

// Every record here carries its Provenance (FR-17). A value the vendor did not give is null, never zero; a zero
// is a value the vendor reported, such as a bid of 0.00 on an option nobody is bidding for.

/// <summary>A US stock or ETF the provider marks optionable (FR-1). Index options are never listed.</summary>
public sealed record OptionableAsset(Ticker Ticker, string Name, string Exchange, Provenance Provenance);

/// <summary>
/// One day the US market trades, from the provider's calendar (FR-4, D-29): its regular open and close on the New York
/// clock. A holiday has no session, and an early close is a <paramref name="Close"/> before 16:00.
/// </summary>
/// <param name="Date">The session's New York date.</param>
/// <param name="Open">The regular open, New York time.</param>
/// <param name="Close">The regular close, New York time.</param>
/// <param name="Provenance">Where the calendar came from, and when it was read.</param>
public sealed record MarketSession(DateOnly Date, TimeOnly Open, TimeOnly Close, Provenance Provenance);

/// <summary>The latest quote and trade for a stock or ETF.</summary>
/// <param name="Ticker">The stock or ETF.</param>
/// <param name="Bid">Best bid per share; null when the vendor gave no quote.</param>
/// <param name="Ask">Best ask per share; null when the vendor gave no quote.</param>
/// <param name="Last">Last trade price per share; null when the vendor gave no trade.</param>
/// <param name="LastTradeAt">When the last trade printed, UTC; null with <paramref name="Last"/>.</param>
/// <param name="Provenance">Its <see cref="Provenance.AsOf"/> is the quote's time, else the trade's.</param>
public sealed record StockQuote(
    Ticker Ticker,
    decimal? Bid,
    decimal? Ask,
    decimal? Last,
    DateTimeOffset? LastTradeAt,
    Provenance Provenance);

/// <summary>One trading day of a stock or ETF, unadjusted for splits and dividends.</summary>
public sealed record DailyBar(
    Ticker Ticker,
    DateOnly Date,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    long Volume,
    Provenance Provenance);

/// <summary>
/// One contract of an option chain for an underlying and expiry (FR-3), with the fields the vendor gives.
/// </summary>
/// <param name="Symbol">The OCC contract symbol.</param>
/// <param name="Underlying">The stock or ETF the contract is on.</param>
/// <param name="Expiry">The expiry date.</param>
/// <param name="Right">Call or put.</param>
/// <param name="Strike">The strike per share.</param>
/// <param name="Bid">Best bid per share; null with no quote.</param>
/// <param name="Ask">Best ask per share; null with no quote.</param>
/// <param name="Last">Last trade price per share; null with no trade.</param>
/// <param name="LastTradeAt">When the last trade printed, UTC; null with <paramref name="Last"/>.</param>
/// <param name="Volume">Contracts traded in the latest session; null when the vendor gave no daily bar.</param>
/// <param name="OpenInterest">Contracts open at the end of the previous session; null when the vendor gave none.</param>
/// <param name="OpenInterestDate">The session <paramref name="OpenInterest"/> describes; null with it.</param>
/// <param name="ImpliedVolatility">Annualised, as a fraction (0.25 is 25%); null when the vendor gave none.</param>
/// <param name="Delta">Per $1 in the underlying, negative for a put; null when the vendor gave none.</param>
/// <param name="Provenance">Its <see cref="Provenance.AsOf"/> is the quote's time, else the latest field's.</param>
public sealed record OptionChainEntry(
    OptionSymbol Symbol,
    Ticker Underlying,
    DateOnly Expiry,
    OptionRight Right,
    decimal Strike,
    decimal? Bid,
    decimal? Ask,
    decimal? Last,
    DateTimeOffset? LastTradeAt,
    long? Volume,
    long? OpenInterest,
    DateOnly? OpenInterestDate,
    decimal? ImpliedVolatility,
    decimal? Delta,
    Provenance Provenance);

/// <summary>A listed option contract, live or expired, with no prices: the terms its OCC symbol carries.</summary>
public sealed record OptionContract(
    OptionSymbol Symbol,
    Ticker Underlying,
    DateOnly Expiry,
    OptionRight Right,
    decimal Strike,
    Provenance Provenance);

/// <summary>One trading day of an option contract. A day with no trade has no bar.</summary>
public sealed record OptionBar(
    OptionSymbol Symbol,
    DateOnly Date,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    long Volume,
    long TradeCount,
    Provenance Provenance);

/// <summary>A cash dividend, per share.</summary>
public sealed record Dividend(
    Ticker Ticker,
    DateOnly ExDate,
    DateOnly? PayableDate,
    decimal CashPerShare,
    bool Special,
    Provenance Provenance);

/// <summary>A forward or reverse split: <paramref name="OldRate"/> shares become <paramref name="NewRate"/>.</summary>
/// <param name="Ticker">The stock or ETF.</param>
/// <param name="ExDate">The first session at the new share count.</param>
/// <param name="OldRate">Shares before.</param>
/// <param name="NewRate">Shares after.</param>
/// <param name="Provenance">Where it came from.</param>
public sealed record Split(
    Ticker Ticker,
    DateOnly ExDate,
    decimal OldRate,
    decimal NewRate,
    Provenance Provenance);

/// <summary>The dividends and splits of one ticker in a date range, each in ex-date order.</summary>
public sealed record CorporateActions(IReadOnlyList<Dividend> Dividends, IReadOnlyList<Split> Splits);
