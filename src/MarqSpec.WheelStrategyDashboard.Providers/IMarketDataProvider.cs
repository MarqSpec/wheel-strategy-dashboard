namespace MarqSpec.WheelStrategyDashboard.Providers;

/// <summary>
/// The one way the product reads market data (D-2): Core, the scan job and the backtest call this, never a vendor.
/// It only reads; there is no order method, and none may be added (D-8, FR-18).
/// </summary>
/// <remarks>
/// Every value carries its <see cref="Provenance"/>, and a value the vendor did not give is null (FR-17).
/// A vendor failure is a <see cref="MarketDataException"/> with its <see cref="MarketDataErrorKind"/> (NFR-3);
/// cancelling the token throws <see cref="OperationCanceledException"/>.
/// Date ranges are inclusive, and a <c>firstDate</c> after its <c>lastDate</c> is an <see cref="ArgumentException"/>.
/// </remarks>
public interface IMarketDataProvider
{
    /// <summary>The US stocks and ETFs the provider marks optionable, in ticker order (FR-1).</summary>
    Task<IReadOnlyList<OptionableAsset>> GetOptionableAssetsAsync(CancellationToken cancellationToken);

    /// <summary>The latest quote and trade for <paramref name="ticker"/>.</summary>
    Task<StockQuote> GetLatestStockQuoteAsync(Ticker ticker, CancellationToken cancellationToken);

    /// <summary>The daily bars of <paramref name="ticker"/> from <paramref name="firstDate"/> to <paramref name="lastDate"/>, in date order; empty when there are none.</summary>
    Task<IReadOnlyList<DailyBar>> GetDailyBarsAsync(Ticker ticker, DateOnly firstDate, DateOnly lastDate,
        CancellationToken cancellationToken);

    /// <summary>Every call and put of <paramref name="underlying"/> expiring on <paramref name="expiry"/>, by strike then right; empty when none is listed.</summary>
    Task<IReadOnlyList<OptionChainEntry>> GetOptionChainAsync(Ticker underlying, DateOnly expiry,
        CancellationToken cancellationToken);

    /// <summary>
    /// Every call and put of <paramref name="underlying"/> expiring from <paramref name="firstExpiry"/> to
    /// <paramref name="lastExpiry"/>, expired contracts included, by expiry, strike then right; empty when none was
    /// listed. The backtest reads which contracts existed from it (FR-13.1).
    /// </summary>
    Task<IReadOnlyList<OptionContract>> GetOptionContractsAsync(Ticker underlying, DateOnly firstExpiry,
        DateOnly lastExpiry, CancellationToken cancellationToken);

    /// <summary>The daily bars of one contract from <paramref name="firstDate"/> to <paramref name="lastDate"/>, in date order. A day with no trade has no bar.</summary>
    Task<IReadOnlyList<OptionBar>> GetOptionBarsAsync(OptionSymbol contract, DateOnly firstDate, DateOnly lastDate,
        CancellationToken cancellationToken);

    /// <summary>
    /// The market's sessions from <paramref name="firstDate"/> to <paramref name="lastDate"/>, in date order: each day
    /// the US market trades, with its regular open and close. A weekend or holiday has none, and an early close closes
    /// before 16:00. The scheduled scan reads its market hours from it (FR-4, D-29).
    /// </summary>
    Task<IReadOnlyList<MarketSession>> GetMarketCalendarAsync(DateOnly firstDate, DateOnly lastDate,
        CancellationToken cancellationToken);

    /// <summary>The cash dividends and splits of <paramref name="ticker"/> with an ex-date from <paramref name="firstDate"/> to <paramref name="lastDate"/>.</summary>
    Task<CorporateActions> GetCorporateActionsAsync(Ticker ticker, DateOnly firstDate, DateOnly lastDate,
        CancellationToken cancellationToken);
}
