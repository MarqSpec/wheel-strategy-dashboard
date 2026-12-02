using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Providers;
using CoreRight = MarqSpec.WheelStrategyDashboard.Core.Wheel.OptionRight;

namespace MarqSpec.WheelStrategyDashboard.Api.Positions;

// reference: REQUIREMENTS.md FR-9, FR-17;
/// <summary>
/// <see cref="ICyclePrices"/> over the market-data provider: the underlying's last trade (else its mid), the open
/// option's ask (else its last trade), and the underlying's close on the day the cycle opened. A provider that
/// fails leaves that price null; the cycle is still shown.
/// </summary>
public sealed partial class MarketCyclePrices(IMarketDataProvider market, ILogger<MarketCyclePrices> logger) : ICyclePrices
{
    /// <inheritdoc/>
    public async Task<CyclePrices> GetAsync(CyclePriceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Ticker.TryParse(request.Underlying, out var ticker))
        {
            return CyclePrices.None;
        }

        var underlying = await ReadAsync(async () =>
        {
            var quote = await market.GetLatestStockQuoteAsync(ticker, cancellationToken);
            return Point(quote.Last ?? Core.Wheel.WheelMath.Mid(quote.Bid, quote.Ask), quote.Provenance);
        }, "stock quote");

        var option = request.OpenOption is not { } open ? null : await ReadAsync(async () =>
        {
            var right = open.Right == CoreRight.Put ? OptionRight.Put : OptionRight.Call;
            var chain = await market.GetOptionChainAsync(ticker, open.Expiry, cancellationToken);
            var entry = chain.FirstOrDefault(e => e.Right == right && e.Strike == open.Strike);
            return entry is null ? null : Point(entry.Ask ?? entry.Last, entry.Provenance);
        }, "option chain");

        var entryPrice = !request.NeedsEntry ? null : await ReadAsync(async () =>
        {
            var bars = await market.GetDailyBarsAsync(ticker, request.OpenedOn, request.OpenedOn, cancellationToken);
            return bars.Count == 0 ? null : Point(bars[0].Close, bars[0].Provenance);
        }, "daily bars");

        return new CyclePrices(underlying, option, entryPrice);
    }

    private static PricePoint? Point(decimal? value, Provenance provenance) =>
        value is { } price ? new PricePoint(price, ToFreshness(provenance.Freshness), provenance.AsOf) : null;

    private static DataFreshness ToFreshness(Freshness freshness) => freshness switch
    {
        Freshness.Live => DataFreshness.Live,
        Freshness.Delayed => DataFreshness.Delayed,
        _ => DataFreshness.Simulated,
    };

    private async Task<PricePoint?> ReadAsync(Func<Task<PricePoint?>> read, string what)
    {
        try
        {
            return await read();
        }
        catch (MarketDataException ex)
        {
            LogPriceUnavailable(logger, what, ex.Kind);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Positions: the {Source} could not be read ({ErrorKind}); the price is shown as missing.")]
    private static partial void LogPriceUnavailable(ILogger logger, string source, MarketDataErrorKind errorKind);
}
