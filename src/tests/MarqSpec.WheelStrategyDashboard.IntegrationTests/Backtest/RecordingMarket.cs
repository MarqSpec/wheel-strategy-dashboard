using MarqSpec.WheelStrategyDashboard.Providers;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Backtest;

// ;
/// <summary>The synthetic market, with every call recorded and its option bars optionally reshaped or failed.</summary>
internal sealed class RecordingMarket(IMarketDataProvider inner) : IMarketDataProvider
{
    public List<string> Calls { get; } = [];

    public Func<IReadOnlyList<OptionBar>, IReadOnlyList<OptionBar>>? ReshapeOptionBars { get; set; }

    public Func<IReadOnlyList<DailyBar>, IReadOnlyList<DailyBar>>? ReshapeDailyBars { get; set; }

    public Func<CorporateActions, CorporateActions>? ReshapeActions { get; set; }

    public int? FailOptionBarsAfter { get; set; }

    /// <summary>Runs before each option-bar read, with how many have been asked for so far.</summary>
    public Action<int>? BeforeOptionBars { get; set; }

    /// <summary>Runs after a daily-bar call is recorded and before the provider is asked, so two loads can overlap.</summary>
    public Func<CancellationToken, Task>? BeforeDailyBars { get; set; }

    /// <summary>Runs after a corporate-actions call is recorded and before the provider is asked, so a load can be held there.</summary>
    public Func<CancellationToken, Task>? BeforeActions { get; set; }

    public Task<IReadOnlyList<OptionableAsset>> GetOptionableAssetsAsync(CancellationToken cancellationToken) =>
        inner.GetOptionableAssetsAsync(cancellationToken);

    public Task<StockQuote> GetLatestStockQuoteAsync(Ticker ticker, CancellationToken cancellationToken) =>
        inner.GetLatestStockQuoteAsync(ticker, cancellationToken);

    public Task<IReadOnlyList<DailyBar>> GetDailyBarsAsync(Ticker ticker, DateOnly firstDate, DateOnly lastDate,
        CancellationToken cancellationToken)
    {
        Calls.Add($"bars {ticker} {firstDate:yyyy-MM-dd} {lastDate:yyyy-MM-dd}");
        return BeforeDailyBars is { } hold
            ? HoldThenBars(ticker, firstDate, lastDate, hold, cancellationToken)
            : DailyBars(ticker, firstDate, lastDate, cancellationToken);
    }

    public Task<IReadOnlyList<OptionChainEntry>> GetOptionChainAsync(Ticker underlying, DateOnly expiry,
        CancellationToken cancellationToken) => inner.GetOptionChainAsync(underlying, expiry, cancellationToken);

    public Task<IReadOnlyList<OptionContract>> GetOptionContractsAsync(Ticker underlying, DateOnly firstExpiry,
        DateOnly lastExpiry, CancellationToken cancellationToken)
    {
        Calls.Add($"contracts {underlying} {firstExpiry:yyyy-MM-dd} {lastExpiry:yyyy-MM-dd}");
        return inner.GetOptionContractsAsync(underlying, firstExpiry, lastExpiry, cancellationToken);
    }

    public async Task<IReadOnlyList<OptionBar>> GetOptionBarsAsync(OptionSymbol contract, DateOnly firstDate,
        DateOnly lastDate, CancellationToken cancellationToken)
    {
        Calls.Add($"option {contract} {firstDate:yyyy-MM-dd} {lastDate:yyyy-MM-dd}");
        var asked = Calls.Count(c => c.StartsWith("option ", StringComparison.Ordinal));
        BeforeOptionBars?.Invoke(asked);
        cancellationToken.ThrowIfCancellationRequested();
        if (asked > FailOptionBarsAfter)
        {
            throw new MarketDataException(MarketDataErrorKind.Unavailable, "Unavailable: synthetic failure.");
        }

        var bars = await inner.GetOptionBarsAsync(contract, firstDate, lastDate, cancellationToken);
        return ReshapeOptionBars?.Invoke(bars) ?? bars;
    }

    private async Task<IReadOnlyList<DailyBar>> HoldThenBars(Ticker ticker, DateOnly firstDate, DateOnly lastDate,
        Func<CancellationToken, Task> hold, CancellationToken cancellationToken)
    {
        await hold(cancellationToken).ConfigureAwait(false);
        return await DailyBars(ticker, firstDate, lastDate, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<DailyBar>> DailyBars(Ticker ticker, DateOnly firstDate, DateOnly lastDate,
        CancellationToken cancellationToken)
    {
        var bars = await inner.GetDailyBarsAsync(ticker, firstDate, lastDate, cancellationToken).ConfigureAwait(false);
        return ReshapeDailyBars?.Invoke(bars) ?? bars;
    }

    public Task<IReadOnlyList<MarketSession>> GetMarketCalendarAsync(DateOnly firstDate, DateOnly lastDate,
        CancellationToken cancellationToken) => inner.GetMarketCalendarAsync(firstDate, lastDate, cancellationToken);

    public async Task<CorporateActions> GetCorporateActionsAsync(Ticker ticker, DateOnly firstDate, DateOnly lastDate,
        CancellationToken cancellationToken)
    {
        Calls.Add($"actions {ticker} {firstDate:yyyy-MM-dd} {lastDate:yyyy-MM-dd}");
        if (BeforeActions is { } hold)
        {
            await hold(cancellationToken).ConfigureAwait(false);
        }

        var actions = await inner.GetCorporateActionsAsync(ticker, firstDate, lastDate, cancellationToken).ConfigureAwait(false);
        return ReshapeActions?.Invoke(actions) ?? actions;
    }
}
