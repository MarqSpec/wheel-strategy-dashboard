using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Providers.Synthetic;

/// <summary>
/// A deterministic synthetic market (UC-5, FR-16): a fixed universe of made-up tickers whose prices, chains and
/// dividends follow from the seed alone, so the same seed and clock always give the same market (NFR-5).
/// Everything it returns is <see cref="Freshness.Simulated"/>. It has no splits, and prices are unadjusted. Its
/// calendar is <see cref="SyntheticCalendar"/>; its bars still fall on every weekday, that calendar's holidays included.
/// </summary>
public sealed class SyntheticMarketDataProvider : IMarketDataProvider
{
    public const string SourceName = "synthetic";

    private const double Drift = 0.06;
    private const double RiskFreeRate = 0.04;
    private const double TradingDaysPerYear = 252;
    private const int ListedDays = 400;

    // Monday 2020-01-06: the first bar of every synthetic series.
    private static readonly DateOnly Epoch = new(2020, 1, 6);

    private static readonly (string Ticker, string Name, string Exchange)[] Universe =
    [
        ("ACME", "Acme Synthetic Corp", "NYSE"),
        ("GLBX", "Globex Synthetic Inc", "NASDAQ"),
        ("INIT", "Initech Synthetic Holdings", "NASDAQ"),
        ("STRK", "Stark Synthetic Industries", "NYSE"),
        ("TYRL", "Tyrell Synthetic Corp", "NYSE"),
        ("UMBR", "Umbrella Synthetic Group", "NYSE"),
        ("WAYN", "Wayne Synthetic Enterprises", "NASDAQ"),
        ("WHLX", "Wheel Synthetic Index ETF", "ARCA"),
    ];

    private static readonly int[] DividendMonths = [2, 5, 8, 11];
    private static readonly OptionRight[] Rights = [OptionRight.Call, OptionRight.Put];

    private readonly int _seed;
    private readonly TimeProvider _clock;

    public SyntheticMarketDataProvider(IOptions<SyntheticMarketOptions> options, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(options);
        _seed = options.Value.Seed;
        _clock = clock;
    }

    public Task<IReadOnlyList<OptionableAsset>> GetOptionableAssetsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var provenance = Now();
        IReadOnlyList<OptionableAsset> assets = [.. Universe
            .Select(u => new OptionableAsset(Ticker.Parse(u.Ticker), u.Name, u.Exchange, provenance))
            .OrderBy(a => a.Ticker.Value, StringComparer.Ordinal)];
        return Task.FromResult(assets);
    }

    public Task<StockQuote> GetLatestStockQuoteAsync(Ticker ticker, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var provenance = Now();
        var lastIndex = BusinessIndexOnOrBefore(Today());
        if (Find(ticker) is not { } stock || lastIndex < 0)
        {
            return Task.FromResult(new StockQuote(ticker, null, null, null, null, provenance));
        }

        var last = Bar(stock, stock.Path(lastIndex), lastIndex).Close;
        var halfSpread = Math.Max(0.01m, Cents(last * 0.0005m));
        return Task.FromResult(new StockQuote(ticker, last - halfSpread, last + halfSpread, last, provenance.AsOf,
            provenance));
    }

    public Task<IReadOnlyList<DailyBar>> GetDailyBarsAsync(Ticker ticker, DateOnly firstDate, DateOnly lastDate,
        CancellationToken cancellationToken)
    {
        RequireRange(firstDate, lastDate);
        cancellationToken.ThrowIfCancellationRequested();
        if (Find(ticker) is not { } stock)
        {
            return Task.FromResult<IReadOnlyList<DailyBar>>([]);
        }

        var days = BusinessDays(Max(firstDate, Epoch), Min(lastDate, Today())).ToList();
        if (days.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<DailyBar>>([]);
        }

        var path = stock.Path(BusinessIndex(days[^1]));
        IReadOnlyList<DailyBar> bars = [.. days.Select(d =>
        {
            var (open, high, low, close, volume) = Bar(stock, path, BusinessIndex(d));
            return new DailyBar(ticker, d, open, high, low, close, volume, SessionProvenance(d));
        })];
        return Task.FromResult(bars);
    }

    public Task<IReadOnlyList<OptionChainEntry>> GetOptionChainAsync(Ticker underlying, DateOnly expiry,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var today = Today();
        var spotIndex = BusinessIndexOnOrBefore(today);
        if (Find(underlying) is not { } stock || spotIndex < 0 || !IsListed(expiry, today))
        {
            return Task.FromResult<IReadOnlyList<OptionChainEntry>>([]);
        }

        var provenance = Now();
        var spot = (double)Bar(stock, stock.Path(spotIndex), spotIndex).Close;
        var years = (expiry.DayNumber - today.DayNumber) / 365.0;
        var openInterestDate = PreviousBusinessDay(today);

        IReadOnlyList<OptionChainEntry> chain = [.. Strikes(spot)
            .SelectMany(strike => Rights.Select(right =>
                Entry(stock, underlying, expiry, right, strike, spot, years, spotIndex, openInterestDate, provenance)))];
        return Task.FromResult(chain);
    }

    public Task<IReadOnlyList<OptionContract>> GetOptionContractsAsync(Ticker underlying, DateOnly firstExpiry,
        DateOnly lastExpiry, CancellationToken cancellationToken)
    {
        RequireRange(firstExpiry, lastExpiry);
        cancellationToken.ThrowIfCancellationRequested();
        var today = Today();
        var todayIndex = BusinessIndexOnOrBefore(today);
        if (Find(underlying) is not { } stock || todayIndex < 0)
        {
            return Task.FromResult<IReadOnlyList<OptionContract>>([]);
        }

        // Each Friday is listed ListedDays before it expires, with strikes around every close it has seen since, as
        // an exchange adds strikes when the price moves; the step follows the close on the listing day.
        var provenance = Now();
        var path = stock.Path(todayIndex);
        var contracts = new List<OptionContract>();
        for (var expiry = NextFriday(Max(firstExpiry, Epoch)); expiry <= lastExpiry; expiry = expiry.AddDays(7))
        {
            var listedOn = Max(Epoch, expiry.AddDays(-ListedDays));
            if (listedOn > today)
            {
                break;
            }

            var closes = BusinessDays(listedOn, Min(expiry, today)).Select(d => path[BusinessIndex(d)]).ToList();
            if (closes.Count == 0)
            {
                continue;
            }

            contracts.AddRange(Strikes(closes[0], closes.Min(), closes.Max())
                .SelectMany(strike => Rights.Select(right => OptionSymbol.Create(underlying, expiry, right, strike)))
                .OrderBy(symbol => symbol.Strike)
                .ThenBy(symbol => symbol.Right)
                .Select(symbol => new OptionContract(symbol, underlying, expiry, symbol.Right, symbol.Strike, provenance)));
        }

        return Task.FromResult<IReadOnlyList<OptionContract>>(contracts);
    }

    public Task<IReadOnlyList<OptionBar>> GetOptionBarsAsync(OptionSymbol contract, DateOnly firstDate,
        DateOnly lastDate, CancellationToken cancellationToken)
    {
        RequireRange(firstDate, lastDate);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Ticker.TryParse(contract.Root, out var root) || Find(root) is not { } stock)
        {
            return Task.FromResult<IReadOnlyList<OptionBar>>([]);
        }

        var first = Max(Max(firstDate, Epoch), contract.Expiry.AddDays(-ListedDays));
        var days = BusinessDays(first, Min(lastDate, Min(Today(), contract.Expiry))).ToList();
        if (days.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<OptionBar>>([]);
        }

        var key = DeterministicRandom.Key(_seed, contract.Value);
        var path = stock.Path(BusinessIndex(days[^1]));
        var bars = new List<OptionBar>();
        foreach (var day in days)
        {
            var index = BusinessIndex(day);
            var spot = (double)Bar(stock, path, index).Close;
            var years = (contract.Expiry.DayNumber - day.DayNumber) / 365.0;
            var theo = Theoretical(stock, contract.Right, spot, (double)contract.Strike, years).Price;
            if (theo < 0.01 || DeterministicRandom.Uniform(key, index, 7) < 0.2)
            {
                continue; // no trade that day, so no bar
            }

            var close = Cents((decimal)theo);
            var open = Math.Max(0.01m, Cents((decimal)(theo * (0.95 + (0.1 * DeterministicRandom.Uniform(key, index, 8))))));
            var high = Cents(Math.Max(open, close) * (1 + (0.05m * (decimal)DeterministicRandom.Uniform(key, index, 9))));
            var low = Math.Max(0.01m, Cents(Math.Min(open, close) * (1 - (0.05m * (decimal)DeterministicRandom.Uniform(key, index, 10)))));
            var volume = 1 + (long)(499 * DeterministicRandom.Uniform(key, index, 11));
            var trades = 1 + (long)((volume - 1) * DeterministicRandom.Uniform(key, index, 12));
            bars.Add(new OptionBar(contract, day, open, Math.Max(high, Math.Max(open, close)), Math.Min(low, Math.Min(open, close)),
                close, volume, trades, SessionProvenance(day)));
        }

        return Task.FromResult<IReadOnlyList<OptionBar>>(bars);
    }

    public Task<IReadOnlyList<MarketSession>> GetMarketCalendarAsync(DateOnly firstDate, DateOnly lastDate,
        CancellationToken cancellationToken)
    {
        RequireRange(firstDate, lastDate);
        cancellationToken.ThrowIfCancellationRequested();
        var provenance = Now();
        var sessions = new List<MarketSession>();
        for (var day = firstDate; day <= lastDate; day = day.AddDays(1))
        {
            if (SyntheticCalendar.CloseOf(day) is { } close)
            {
                sessions.Add(new MarketSession(day, SyntheticCalendar.Open, close, provenance));
            }
        }

        return Task.FromResult<IReadOnlyList<MarketSession>>(sessions);
    }

    public Task<CorporateActions> GetCorporateActionsAsync(Ticker ticker, DateOnly firstDate, DateOnly lastDate,
        CancellationToken cancellationToken)
    {
        RequireRange(firstDate, lastDate);
        cancellationToken.ThrowIfCancellationRequested();
        if (Find(ticker) is not { DividendYield: > 0 } stock)
        {
            return Task.FromResult(new CorporateActions([], []));
        }

        var provenance = Now();
        var announcedUntil = Today().AddDays(30);
        var cash = Math.Max(0.01m, Cents((decimal)(stock.BasePrice * stock.DividendYield / 4)));
        IReadOnlyList<Dividend> dividends = [.. Enumerable.Range(firstDate.Year, lastDate.Year - firstDate.Year + 1)
            .SelectMany(year => DividendMonths.Select(month => NextBusinessDay(new DateOnly(year, month, 15))))
            .Where(ex => ex >= firstDate && ex <= lastDate && ex >= Epoch && ex <= announcedUntil)
            .Select(ex => new Dividend(ticker, ex, ex.AddDays(14), cash, Special: false, provenance))];
        return Task.FromResult(new CorporateActions(dividends, []));
    }

    private OptionChainEntry Entry(Stock stock, Ticker underlying, DateOnly expiry, OptionRight right, decimal strike,
        double spot, double years, long dayIndex, DateOnly openInterestDate, Provenance provenance)
    {
        var symbol = OptionSymbol.Create(underlying, expiry, right, strike);
        var key = DeterministicRandom.Key(_seed, symbol.Value);
        var volatility = Skewed(stock, spot, (double)strike);
        var (theo, delta) = BlackScholes.Price(right, spot, (double)strike, years, RiskFreeRate, stock.DividendYield, volatility);

        var halfSpread = Math.Max(0.01m, Cents((decimal)(theo * (0.02 + (0.04 * DeterministicRandom.Uniform(key, 0, 1))))));
        var rawBid = Cents((decimal)theo) - halfSpread;
        decimal? bid = rawBid > 0m ? rawBid : null; // nobody bidding: missing, not zero (FR-17)
        var ask = Math.Max((bid ?? 0m) + 0.01m, Cents((decimal)theo) + halfSpread);
        var traded = theo >= 0.01 && DeterministicRandom.Uniform(key, dayIndex, 2) >= 0.15;
        var openInterestKnown = DeterministicRandom.Uniform(key, 0, 4) >= 0.05;

        return new OptionChainEntry(
            symbol,
            underlying,
            expiry,
            right,
            strike,
            bid,
            ask,
            traded ? Math.Max(0.01m, Cents((decimal)theo)) : null,
            traded ? provenance.AsOf.AddMinutes(-(1 + (30 * DeterministicRandom.Uniform(key, dayIndex, 6)))) : null,
            traded ? 1 + (long)(1999 * DeterministicRandom.Uniform(key, dayIndex, 3)) : null,
            openInterestKnown ? 1 + (long)(19999 * DeterministicRandom.Uniform(key, 0, 5)) : null,
            openInterestKnown ? openInterestDate : null,
            decimal.Round((decimal)volatility, 4),
            decimal.Round((decimal)delta, 4),
            provenance);
    }

    private static (double Price, double Delta) Theoretical(Stock stock, OptionRight right, double spot, double strike,
        double years) =>
        BlackScholes.Price(right, spot, strike, years, RiskFreeRate, stock.DividendYield, Skewed(stock, spot, strike));

    // A put skew: volatility rises as the strike falls below spot.
    private static double Skewed(Stock stock, double spot, double strike) =>
        Math.Max(0.05, stock.Volatility * (1 + (0.15 * (1 - (strike / spot)))));

    private static IEnumerable<decimal> Strikes(double spot) => Strikes(spot, spot, spot);

    // Every strike from 70% of the lowest price to 130% of the highest, at the step for the reference price.
    private static IEnumerable<decimal> Strikes(double reference, double lowest, double highest)
    {
        var step = reference < 50 ? 1m : reference < 200 ? 5m : 10m;
        var low = Math.Ceiling((decimal)(lowest * 0.7) / step) * step;
        for (var strike = Math.Max(step, low); strike <= (decimal)(highest * 1.3); strike += step)
        {
            yield return strike;
        }
    }

    private static (decimal Open, decimal High, decimal Low, decimal Close, long Volume) Bar(Stock stock, double[] path, long index)
    {
        var close = Cents((decimal)path[index]);
        var previous = index == 0 ? stock.BasePrice : path[index - 1];
        var dailyVolatility = stock.Volatility / Math.Sqrt(TradingDaysPerYear);
        var open = Cents((decimal)(previous * Math.Exp(0.3 * dailyVolatility * DeterministicRandom.Normal(stock.Key, index, 20))));
        var high = Cents(Math.Max(open, close) * (1 + (0.01m * (decimal)DeterministicRandom.Uniform(stock.Key, index, 22))));
        var low = Cents(Math.Min(open, close) * (1 - (0.01m * (decimal)DeterministicRandom.Uniform(stock.Key, index, 23))));
        var volume = 100_000 + (long)(5_000_000 * DeterministicRandom.Uniform(stock.Key, index, 24));
        return (open, Math.Max(high, Math.Max(open, close)), Math.Min(low, Math.Min(open, close)), close, volume);
    }

    private Stock? Find(Ticker ticker) =>
        Universe.Any(u => u.Ticker == ticker.Value) ? new Stock(_seed, ticker.Value) : null;

    private static bool IsListed(DateOnly expiry, DateOnly today) =>
        expiry.DayOfWeek == DayOfWeek.Friday && expiry > today && expiry.DayNumber - today.DayNumber <= ListedDays;

    private Provenance Now() => new(SourceName, Freshness.Simulated, _clock.GetUtcNow().ToUniversalTime());

    // A daily value describes its session's close, taken as 21:00 UTC; today's is as of now.
    private Provenance SessionProvenance(DateOnly day)
    {
        var close = new DateTimeOffset(day.ToDateTime(new TimeOnly(21, 0)), TimeSpan.Zero);
        var now = _clock.GetUtcNow().ToUniversalTime();
        return new Provenance(SourceName, Freshness.Simulated, close < now ? close : now);
    }

    private DateOnly Today() => DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);

    private static void RequireRange(DateOnly firstDate, DateOnly lastDate)
    {
        if (firstDate > lastDate)
        {
            throw new ArgumentException("Validation: the first date is after the last.", nameof(firstDate));
        }
    }

    private static bool IsBusinessDay(DateOnly day) => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    private static IEnumerable<DateOnly> BusinessDays(DateOnly first, DateOnly last)
    {
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            if (IsBusinessDay(day))
            {
                yield return day;
            }
        }
    }

    private static long BusinessIndex(DateOnly businessDay)
    {
        var days = businessDay.DayNumber - Epoch.DayNumber;
        return ((days / 7) * 5) + (days % 7);
    }

    private static long BusinessIndexOnOrBefore(DateOnly day)
    {
        while (!IsBusinessDay(day))
        {
            day = day.AddDays(-1);
        }

        return day < Epoch ? -1 : BusinessIndex(day);
    }

    private static DateOnly PreviousBusinessDay(DateOnly day)
    {
        do
        {
            day = day.AddDays(-1);
        }
        while (!IsBusinessDay(day));
        return day;
    }

    private static DateOnly NextFriday(DateOnly day)
    {
        while (day.DayOfWeek != DayOfWeek.Friday)
        {
            day = day.AddDays(1);
        }

        return day;
    }

    private static DateOnly NextBusinessDay(DateOnly day)
    {
        while (!IsBusinessDay(day))
        {
            day = day.AddDays(1);
        }

        return day;
    }

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    private static decimal Cents(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private sealed class Stock
    {
        public Stock(int seed, string ticker)
        {
            Key = DeterministicRandom.Key(seed, ticker);
            BasePrice = 20 + (380 * DeterministicRandom.Uniform(Key, -1, 0));
            Volatility = 0.2 + (0.4 * DeterministicRandom.Uniform(Key, -1, 1));
            DividendYield = DeterministicRandom.Uniform(Key, -1, 2) < 0.5 ? 0 : 0.01 + (0.02 * DeterministicRandom.Uniform(Key, -1, 3));
        }

        public ulong Key { get; }

        public double BasePrice { get; }

        public double Volatility { get; }

        public double DividendYield { get; }

        /// <summary>The closes from the epoch to <paramref name="lastIndex"/>: a geometric random walk.</summary>
        public double[] Path(long lastIndex)
        {
            var closes = new double[lastIndex + 1];
            var dailyVolatility = Volatility / Math.Sqrt(TradingDaysPerYear);
            var dailyDrift = (Drift - (Volatility * Volatility / 2)) / TradingDaysPerYear;
            var logPrice = Math.Log(BasePrice);
            for (var i = 0L; i <= lastIndex; i++)
            {
                if (i > 0)
                {
                    logPrice += dailyDrift + (dailyVolatility * DeterministicRandom.Normal(Key, i, 10));
                }

                closes[i] = Math.Exp(logPrice);
            }

            return closes;
        }
    }
}
