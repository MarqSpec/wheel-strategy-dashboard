using System.Globalization;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Refit;

namespace MarqSpec.WheelStrategyDashboard.Providers.Alpaca;

/// <summary>
/// <see cref="IMarketDataProvider"/> over Alpaca (D-2): market data from the Market Data API, and the optionable
/// universe and open interest from the Trading API host's read-only reference endpoints. It calls no other
/// endpoint and has no order path (D-8). Freshness follows the configured feeds: the free <c>indicative</c>
/// options feed is <see cref="Freshness.Delayed"/>, and corporate actions are always delayed.
/// </summary>
public sealed partial class AlpacaMarketDataProvider : IMarketDataProvider
{
    public const string SourceName = "alpaca";

    private const int MaxPages = 50;
    private const int BarPageSize = 10000;
    private const int ChainPageSize = 1000;
    private const int ContractPageSize = 10000;
    private const int CorporateActionPageSize = 1000;
    private const string Daily = "1Day";

    // Alpaca filters corporate actions by process date, which trails the ex-date by up to a payment cycle.
    private const int ProcessDateLagDays = 61;

    private readonly IAlpacaMarketDataApi _data;
    private readonly IAlpacaReferenceApi _reference;
    private readonly AlpacaOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<AlpacaMarketDataProvider> _logger;

    internal AlpacaMarketDataProvider(IAlpacaMarketDataApi data, IAlpacaReferenceApi reference,
        IOptions<AlpacaOptions> options, TimeProvider clock, ILogger<AlpacaMarketDataProvider> logger)
    {
        _data = data;
        _reference = reference;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    private Freshness StockFreshness => _options.StockFeed switch
    {
        "delayed_sip" => Freshness.Delayed,
        _ => Freshness.Live,
    };

    private Freshness OptionFreshness => _options.OptionFeed switch
    {
        "opra" => Freshness.Live,
        _ => Freshness.Delayed,
    };

    // Historical bars take no delayed_sip; SIP history older than 15 minutes is what it serves.
    private string BarFeed => _options.StockFeed == "delayed_sip" ? "sip" : _options.StockFeed;

    public async Task<IReadOnlyList<OptionableAsset>> GetOptionableAssetsAsync(CancellationToken cancellationToken)
    {
        var assets = await CallAsync(nameof(GetOptionableAssetsAsync),
            ct => _reference.GetAssetsAsync("active", "us_equity", "has_options", ct), cancellationToken).ConfigureAwait(false);
        var provenance = Now(Freshness.Live);

        return [.. assets
            .Where(a => a.Class == "us_equity")
            .Select(a => Ticker.TryParse(a.Symbol, out var ticker) ? new OptionableAsset(ticker, a.Name, a.Exchange, provenance) : null)
            .OfType<OptionableAsset>()
            .OrderBy(a => a.Ticker.Value, StringComparer.Ordinal)];
    }

    public async Task<StockQuote> GetLatestStockQuoteAsync(Ticker ticker, CancellationToken cancellationToken)
    {
        AlpacaStockSnapshot snapshot;
        try
        {
            snapshot = await CallAsync(nameof(GetLatestStockQuoteAsync),
                ct => _data.GetStockSnapshotAsync(ticker.Value, _options.StockFeed, ct), cancellationToken).ConfigureAwait(false);
        }
        catch (MarketDataException ex) when (ex.InnerException is ApiException { StatusCode: HttpStatusCode.NotFound })
        {
            return new StockQuote(ticker, null, null, null, null, Now(StockFreshness));
        }

        var quote = snapshot.LatestQuote;
        var trade = snapshot.LatestTrade is { Price: > 0 } t ? t : null;
        var asOf = quote?.Timestamp ?? trade?.Timestamp ?? _clock.GetUtcNow();
        return new StockQuote(ticker, Price(quote?.Bid), Price(quote?.Ask), trade?.Price, trade?.Timestamp.ToUniversalTime(),
            new Provenance(SourceName, StockFreshness, asOf.ToUniversalTime()));
    }

    public async Task<IReadOnlyList<DailyBar>> GetDailyBarsAsync(Ticker ticker, DateOnly firstDate, DateOnly lastDate,
        CancellationToken cancellationToken)
    {
        RequireRange(firstDate, lastDate);
        var bars = await AllPagesAsync(nameof(GetDailyBarsAsync),
            (page, ct) => _data.GetStockBarsAsync(ticker.Value, Daily, Day(firstDate), Day(lastDate), "raw", BarFeed,
                BarPageSize, page, ct),
            response => response.NextPageToken, response => response.Bars ?? [], cancellationToken).ConfigureAwait(false);

        return [.. bars
            .Select(b => new DailyBar(ticker, SessionDate(b), b.Open, b.High, b.Low, b.Close, b.Volume,
                SessionProvenance(SessionDate(b), StockFreshness)))
            .OrderBy(b => b.Date)];
    }

    public async Task<IReadOnlyList<OptionChainEntry>> GetOptionChainAsync(Ticker underlying, DateOnly expiry,
        CancellationToken cancellationToken)
    {
        var snapshots = await AllPagesAsync(nameof(GetOptionChainAsync),
            (page, ct) => _data.GetOptionChainAsync(underlying.Value, _options.OptionFeed, Day(expiry), ChainPageSize, page, ct),
            response => response.NextPageToken, response => response.Snapshots ?? [], cancellationToken).ConfigureAwait(false);
        var contracts = await AllPagesAsync(nameof(GetOptionChainAsync),
            (page, ct) => _reference.GetOptionContractsAsync(underlying.Value, Day(expiry), null, null, null, ContractPageSize, page, ct),
            response => response.NextPageToken, response => response.OptionContracts ?? [], cancellationToken).ConfigureAwait(false);

        var snapshotBySymbol = snapshots.GroupBy(s => s.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
        var contractBySymbol = contracts.GroupBy(c => c.Symbol, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        return [.. snapshotBySymbol.Keys.Union(contractBySymbol.Keys, StringComparer.Ordinal)
            .Select(symbol => TryParseOption(symbol, out var parsed) && parsed.Expiry == expiry
                ? Entry(parsed, underlying, snapshotBySymbol.GetValueOrDefault(symbol), contractBySymbol.GetValueOrDefault(symbol))
                : null)
            .OfType<OptionChainEntry>()
            .OrderBy(e => e.Strike)
            .ThenBy(e => e.Right)];
    }

    public async Task<IReadOnlyList<OptionContract>> GetOptionContractsAsync(Ticker underlying, DateOnly firstExpiry,
        DateOnly lastExpiry, CancellationToken cancellationToken)
    {
        RequireRange(firstExpiry, lastExpiry);

        // Alpaca lists only active contracts unless asked; an expired one is inactive.
        var listed = new List<AlpacaOptionContract>();
        foreach (var status in (string[])["active", "inactive"])
        {
            listed.AddRange(await AllPagesAsync(nameof(GetOptionContractsAsync),
                (page, ct) => _reference.GetOptionContractsAsync(underlying.Value, null, Day(firstExpiry), Day(lastExpiry),
                    status, ContractPageSize, page, ct),
                response => response.NextPageToken, response => response.OptionContracts ?? [], cancellationToken)
                .ConfigureAwait(false));
        }

        var provenance = Now(OptionFreshness);

        // An adjusted contract after a split carries another root (ACME1); it is not the underlying's own.
        return [.. listed
            .Select(c => c.Symbol)
            .Distinct(StringComparer.Ordinal)
            .Select(symbol => TryParseOption(symbol, out var parsed) && parsed.Root == underlying.Value
                && parsed.Expiry >= firstExpiry && parsed.Expiry <= lastExpiry
                ? new OptionContract(parsed, underlying, parsed.Expiry, parsed.Right, parsed.Strike, provenance)
                : null)
            .OfType<OptionContract>()
            .OrderBy(c => c.Expiry)
            .ThenBy(c => c.Strike)
            .ThenBy(c => c.Right)];
    }

    public async Task<IReadOnlyList<OptionBar>> GetOptionBarsAsync(OptionSymbol contract, DateOnly firstDate,
        DateOnly lastDate, CancellationToken cancellationToken)
    {
        RequireRange(firstDate, lastDate);
        var bars = await AllPagesAsync(nameof(GetOptionBarsAsync),
            (page, ct) => _data.GetOptionBarsAsync(contract.Value, Daily, Day(firstDate), Day(lastDate), BarPageSize, page, ct),
            response => response.NextPageToken,
            response => response.Bars?.GetValueOrDefault(contract.Value) ?? [], cancellationToken).ConfigureAwait(false);

        return [.. bars
            .Select(b => new OptionBar(contract, SessionDate(b), b.Open, b.High, b.Low, b.Close, b.Volume, b.TradeCount,
                SessionProvenance(SessionDate(b), OptionFreshness)))
            .OrderBy(b => b.Date)];
    }

    public async Task<CorporateActions> GetCorporateActionsAsync(Ticker ticker, DateOnly firstDate, DateOnly lastDate,
        CancellationToken cancellationToken)
    {
        RequireRange(firstDate, lastDate);
        var pages = await AllPagesAsync(nameof(GetCorporateActionsAsync),
            (page, ct) => _data.GetCorporateActionsAsync(ticker.Value, "cash_dividend,forward_split,reverse_split",
                Day(firstDate), Day(lastDate.AddDays(ProcessDateLagDays)), CorporateActionPageSize, page, ct),
            response => response.NextPageToken,
            response => response.CorporateActions is { } actions ? [actions] : Array.Empty<AlpacaCorporateActions>(),
            cancellationToken).ConfigureAwait(false);
        var provenance = Now(Freshness.Delayed);

        bool InRange(DateOnly exDate) => exDate >= firstDate && exDate <= lastDate;
        IReadOnlyList<Dividend> dividends = [.. pages.SelectMany(p => p.CashDividends ?? [])
            .Where(d => InRange(d.ExDate))
            .Select(d => new Dividend(ticker, d.ExDate, d.PayableDate, d.Rate, d.Special, provenance))
            .OrderBy(d => d.ExDate)];
        IReadOnlyList<Split> splits = [.. pages.SelectMany(p => (p.ForwardSplits ?? []).Concat(p.ReverseSplits ?? []))
            .Where(s => InRange(s.ExDate))
            .Select(s => new Split(ticker, s.ExDate, s.OldRate, s.NewRate, provenance))
            .OrderBy(s => s.ExDate)];
        return new CorporateActions(dividends, splits);
    }

    public async Task<IReadOnlyList<MarketSession>> GetMarketCalendarAsync(DateOnly firstDate, DateOnly lastDate,
        CancellationToken cancellationToken)
    {
        RequireRange(firstDate, lastDate);
        var days = await CallAsync(nameof(GetMarketCalendarAsync),
            ct => _reference.GetCalendarAsync(Day(firstDate), Day(lastDate), ct), cancellationToken).ConfigureAwait(false);
        var provenance = Now(Freshness.Live);

        var sessions = new List<MarketSession>(days.Count);
        foreach (var day in days.Where(d => d.Date >= firstDate && d.Date <= lastDate))
        {
            if (!TryParseTime(day.Open, out var open) || !TryParseTime(day.Close, out var close) || close <= open)
            {
                LogCallFailed(nameof(GetMarketCalendarAsync), MarketDataErrorKind.InvalidResponse);
                throw new MarketDataException(MarketDataErrorKind.InvalidResponse,
                    "InvalidResponse: Alpaca's calendar gave a session without a readable open and close.");
            }

            sessions.Add(new MarketSession(day.Date, open, close, provenance));
        }

        return [.. sessions.DistinctBy(s => s.Date).OrderBy(s => s.Date)];
    }

    private OptionChainEntry Entry(OptionSymbol symbol, Ticker underlying, AlpacaOptionSnapshot? snapshot,
        AlpacaOptionContract? contract)
    {
        var quote = snapshot?.LatestQuote;
        var trade = snapshot?.LatestTrade is { Price: > 0 } t ? t : null;
        var dailyBar = snapshot?.DailyBar;
        var asOf = quote?.Timestamp
            ?? new[] { trade?.Timestamp, dailyBar?.Timestamp }.Max()
            ?? _clock.GetUtcNow();
        var hasOpenInterest = contract?.OpenInterest is not null;

        return new OptionChainEntry(
            symbol,
            underlying,
            symbol.Expiry,
            symbol.Right,
            symbol.Strike,
            Price(quote?.Bid),
            Price(quote?.Ask),
            trade?.Price,
            trade?.Timestamp.ToUniversalTime(),
            dailyBar?.Volume,
            contract?.OpenInterest,
            hasOpenInterest ? contract?.OpenInterestDate : null,
            snapshot?.ImpliedVolatility,
            snapshot?.Greeks?.Delta,
            new Provenance(SourceName, OptionFreshness, asOf.ToUniversalTime()));
    }

    private async Task<T> CallAsync<T>(string operation, Func<CancellationToken, Task<T>> call,
        CancellationToken cancellationToken)
    {
        try
        {
            return await AlpacaErrors.CallAsync(call, _clock, cancellationToken).ConfigureAwait(false);
        }
        catch (MarketDataException ex)
        {
            LogCallFailed(operation, ex.Kind);
            throw;
        }
    }

    private async Task<List<TItem>> AllPagesAsync<TPage, TItem>(string operation,
        Func<string?, CancellationToken, Task<TPage>> fetch, Func<TPage, string?> nextPage,
        Func<TPage, IEnumerable<TItem>> items, CancellationToken cancellationToken)
    {
        var all = new List<TItem>();
        string? page = null;
        for (var count = 0; count < MaxPages; count++)
        {
            var current = page;
            var response = await CallAsync(operation, ct => fetch(current, ct), cancellationToken).ConfigureAwait(false);
            all.AddRange(items(response));
            page = nextPage(response);
            if (string.IsNullOrEmpty(page))
            {
                return all;
            }
        }

        LogCallFailed(operation, MarketDataErrorKind.InvalidResponse);
        throw new MarketDataException(MarketDataErrorKind.InvalidResponse,
            $"InvalidResponse: Alpaca returned more than {MaxPages} pages; narrow the request.");
    }

    private static decimal? Price(decimal? price) => price > 0 ? price : null;

    private static bool TryParseTime(string? text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    private static bool TryParseOption(string symbol, out OptionSymbol parsed)
    {
        try
        {
            parsed = OptionSymbol.Parse(symbol);
            return true;
        }
        catch (FormatException)
        {
            parsed = default;
            return false;
        }
    }

    // A daily bar's t is midnight New York time, which is the session's date in UTC too.
    private static DateOnly SessionDate(AlpacaBar bar) => DateOnly.FromDateTime(bar.Timestamp.UtcDateTime);

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private Provenance Now(Freshness freshness) => new(SourceName, freshness, _clock.GetUtcNow().ToUniversalTime());

    // A daily value describes its session's close, taken as 21:00 UTC; today's is as of now.
    private Provenance SessionProvenance(DateOnly day, Freshness freshness)
    {
        var close = new DateTimeOffset(day.ToDateTime(new TimeOnly(21, 0)), TimeSpan.Zero);
        var now = _clock.GetUtcNow().ToUniversalTime();
        return new Provenance(SourceName, freshness, close < now ? close : now);
    }

    private static void RequireRange(DateOnly firstDate, DateOnly lastDate)
    {
        if (firstDate > lastDate)
        {
            throw new ArgumentException("Validation: the first date is after the last.", nameof(firstDate));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Alpaca {Operation} failed: {ErrorKind}")]
    private partial void LogCallFailed(string operation, MarketDataErrorKind errorKind);
}
