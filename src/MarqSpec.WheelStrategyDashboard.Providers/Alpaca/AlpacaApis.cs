using Refit;

namespace MarqSpec.WheelStrategyDashboard.Providers.Alpaca;

/// <summary>
/// Alpaca's Market Data API (<c>https://data.alpaca.markets</c>): every method is a GET of market data.
/// </summary>
// reference: INTERFACES.md Interface A
internal interface IAlpacaMarketDataApi
{
    [Get("/v2/stocks/{symbol}/snapshot")]
    Task<AlpacaStockSnapshot> GetStockSnapshotAsync(string symbol, [AliasAs("feed")] string feed,
        CancellationToken cancellationToken);

    [Get("/v2/stocks/{symbol}/bars")]
    Task<AlpacaStockBarsResponse> GetStockBarsAsync(string symbol, [AliasAs("timeframe")] string timeframe,
        [AliasAs("start")] string start, [AliasAs("end")] string end, [AliasAs("adjustment")] string adjustment,
        [AliasAs("feed")] string feed, [AliasAs("limit")] int limit, [AliasAs("page_token")] string? pageToken,
        CancellationToken cancellationToken);

    [Get("/v1beta1/options/snapshots/{underlying}")]
    Task<AlpacaOptionChainResponse> GetOptionChainAsync(string underlying, [AliasAs("feed")] string feed,
        [AliasAs("expiration_date")] string expirationDate, [AliasAs("limit")] int limit,
        [AliasAs("page_token")] string? pageToken, CancellationToken cancellationToken);

    [Get("/v1beta1/options/bars")]
    Task<AlpacaOptionBarsResponse> GetOptionBarsAsync([AliasAs("symbols")] string symbols,
        [AliasAs("timeframe")] string timeframe, [AliasAs("start")] string start, [AliasAs("end")] string end,
        [AliasAs("limit")] int limit, [AliasAs("page_token")] string? pageToken, CancellationToken cancellationToken);

    [Get("/v1/corporate-actions")]
    Task<AlpacaCorporateActionsResponse> GetCorporateActionsAsync([AliasAs("symbols")] string symbols,
        [AliasAs("types")] string types, [AliasAs("start")] string start, [AliasAs("end")] string end,
        [AliasAs("limit")] int limit, [AliasAs("page_token")] string? pageToken, CancellationToken cancellationToken);
}

/// <summary>
/// The three read-only reference endpoints of Alpaca's Trading API host: the optionable universe, contract open
/// interest and the market calendar. Nothing else of that host is declared, and nothing here may write (D-8).
/// </summary>
// reference: INTERFACES.md Interface A
internal interface IAlpacaReferenceApi
{
    [Get("/v2/assets")]
    Task<IReadOnlyList<AlpacaAsset>> GetAssetsAsync([AliasAs("status")] string status,
        [AliasAs("asset_class")] string assetClass, [AliasAs("attributes")] string attributes,
        CancellationToken cancellationToken);

    [Get("/v2/options/contracts")]
    Task<AlpacaOptionContractsResponse> GetOptionContractsAsync([AliasAs("underlying_symbols")] string underlyingSymbols,
        [AliasAs("expiration_date")] string? expirationDate, [AliasAs("expiration_date_gte")] string? firstExpiry,
        [AliasAs("expiration_date_lte")] string? lastExpiry, [AliasAs("status")] string? status, [AliasAs("limit")] int limit,
        [AliasAs("page_token")] string? pageToken, CancellationToken cancellationToken);

    [Get("/v2/calendar")]
    Task<IReadOnlyList<AlpacaCalendarDay>> GetCalendarAsync([AliasAs("start")] string start, [AliasAs("end")] string end,
        CancellationToken cancellationToken);
}
