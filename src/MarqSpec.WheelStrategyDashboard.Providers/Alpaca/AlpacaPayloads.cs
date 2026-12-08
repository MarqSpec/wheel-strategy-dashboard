using System.Text.Json.Serialization;

namespace MarqSpec.WheelStrategyDashboard.Providers.Alpaca;

// Alpaca's wire shapes, read only as far as the adapter needs them (INTERFACES.md A.5).
// They never leave the adapter: it maps them to the provider's records at the boundary.

internal sealed record AlpacaBar(
    [property: JsonPropertyName("t")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("o")] decimal Open,
    [property: JsonPropertyName("h")] decimal High,
    [property: JsonPropertyName("l")] decimal Low,
    [property: JsonPropertyName("c")] decimal Close,
    [property: JsonPropertyName("v")] long Volume,
    [property: JsonPropertyName("n")] long TradeCount,
    [property: JsonPropertyName("vw")] decimal? Vwap);

internal sealed record AlpacaTrade(
    [property: JsonPropertyName("t")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("p")] decimal Price);

/// <summary>A price of 0 means no active bid or ask.</summary>
internal sealed record AlpacaQuote(
    [property: JsonPropertyName("t")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("bp")] decimal Bid,
    [property: JsonPropertyName("ap")] decimal Ask);

internal sealed record AlpacaStockSnapshot(
    [property: JsonPropertyName("latestTrade")] AlpacaTrade? LatestTrade,
    [property: JsonPropertyName("latestQuote")] AlpacaQuote? LatestQuote,
    [property: JsonPropertyName("dailyBar")] AlpacaBar? DailyBar);

internal sealed record AlpacaStockBarsResponse(
    [property: JsonPropertyName("bars")] IReadOnlyList<AlpacaBar>? Bars,
    [property: JsonPropertyName("next_page_token")] string? NextPageToken);

internal sealed record AlpacaGreeks([property: JsonPropertyName("delta")] decimal? Delta);

internal sealed record AlpacaOptionSnapshot(
    [property: JsonPropertyName("latestQuote")] AlpacaQuote? LatestQuote,
    [property: JsonPropertyName("latestTrade")] AlpacaTrade? LatestTrade,
    [property: JsonPropertyName("dailyBar")] AlpacaBar? DailyBar,
    [property: JsonPropertyName("greeks")] AlpacaGreeks? Greeks,
    [property: JsonPropertyName("impliedVolatility")] decimal? ImpliedVolatility);

internal sealed record AlpacaOptionChainResponse(
    [property: JsonPropertyName("snapshots")] Dictionary<string, AlpacaOptionSnapshot>? Snapshots,
    [property: JsonPropertyName("next_page_token")] string? NextPageToken);

internal sealed record AlpacaOptionBarsResponse(
    [property: JsonPropertyName("bars")] Dictionary<string, IReadOnlyList<AlpacaBar>>? Bars,
    [property: JsonPropertyName("next_page_token")] string? NextPageToken);

internal sealed record AlpacaCashDividend(
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("ex_date")] DateOnly ExDate,
    [property: JsonPropertyName("payable_date")] DateOnly? PayableDate,
    [property: JsonPropertyName("rate")] decimal Rate,
    [property: JsonPropertyName("special")] bool Special);

internal sealed record AlpacaSplit(
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("ex_date")] DateOnly ExDate,
    [property: JsonPropertyName("old_rate")] decimal OldRate,
    [property: JsonPropertyName("new_rate")] decimal NewRate);

internal sealed record AlpacaCorporateActions(
    [property: JsonPropertyName("cash_dividends")] IReadOnlyList<AlpacaCashDividend>? CashDividends,
    [property: JsonPropertyName("forward_splits")] IReadOnlyList<AlpacaSplit>? ForwardSplits,
    [property: JsonPropertyName("reverse_splits")] IReadOnlyList<AlpacaSplit>? ReverseSplits);

internal sealed record AlpacaCorporateActionsResponse(
    [property: JsonPropertyName("corporate_actions")] AlpacaCorporateActions? CorporateActions,
    [property: JsonPropertyName("next_page_token")] string? NextPageToken);

internal sealed record AlpacaAsset(
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("exchange")] string Exchange,
    [property: JsonPropertyName("class")] string Class,
    [property: JsonPropertyName("status")] string Status);

/// <summary>Open interest arrives as a string ("237").</summary>
internal sealed record AlpacaOptionContract(
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("open_interest"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] long? OpenInterest,
    [property: JsonPropertyName("open_interest_date")] DateOnly? OpenInterestDate);

internal sealed record AlpacaOptionContractsResponse(
    [property: JsonPropertyName("option_contracts")] IReadOnlyList<AlpacaOptionContract>? OptionContracts,
    [property: JsonPropertyName("next_page_token")] string? NextPageToken);

/// <summary>One trading day of Alpaca's calendar; <c>open</c> and <c>close</c> are New York times, "09:30".</summary>
internal sealed record AlpacaCalendarDay(
    [property: JsonPropertyName("date")] DateOnly Date,
    [property: JsonPropertyName("open")] string Open,
    [property: JsonPropertyName("close")] string Close);

[JsonSourceGenerationOptions(NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(AlpacaStockSnapshot))]
[JsonSerializable(typeof(AlpacaStockBarsResponse))]
[JsonSerializable(typeof(AlpacaOptionChainResponse))]
[JsonSerializable(typeof(AlpacaOptionBarsResponse))]
[JsonSerializable(typeof(AlpacaCorporateActionsResponse))]
[JsonSerializable(typeof(IReadOnlyList<AlpacaAsset>))]
[JsonSerializable(typeof(AlpacaOptionContractsResponse))]
[JsonSerializable(typeof(IReadOnlyList<AlpacaCalendarDay>))]
internal sealed partial class AlpacaJsonContext : JsonSerializerContext;
