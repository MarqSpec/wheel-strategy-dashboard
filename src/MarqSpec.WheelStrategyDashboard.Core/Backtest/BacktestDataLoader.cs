using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using CoreRight = MarqSpec.WheelStrategyDashboard.Core.Wheel.OptionRight;
using ProviderFreshness = MarqSpec.WheelStrategyDashboard.Providers.Freshness;
using ProviderRight = MarqSpec.WheelStrategyDashboard.Providers.OptionRight;

namespace MarqSpec.WheelStrategyDashboard.Core.Backtest;

// reference: REQUIREMENTS.md FR-13, FR-17, D-10;
/// <summary>
/// Loads the backtest's market data once and caches it (FR-13): each ticker's daily bars, its cash dividends, and the
/// daily bars of every contract that could be held in the range, each with its IV and delta solved by
/// <see cref="BarGreeks"/>. A request inside one range already loaded with the same or wider settings is read from the
/// cache and calls no provider; one that runs on past such a range loads only the sessions after it, and any other is
/// loaded whole. Today's session is never cached, since its bar is not final. What a request reads is fixed by the
/// request alone (<see cref="ReadAsync"/>), whatever was loaded before. It reads the market and nothing else (D-8).
/// </summary>
public sealed partial class BacktestDataLoader(
    WheelDbContext db, IMarketDataProvider market, TimeProvider clock, ILogger<BacktestDataLoader> logger)
{
    /// <summary>The longest days to expiry a load may ask for.</summary>
    public const int MaxDaysToExpiryLimit = 365;

    /// <summary>
    /// Makes sure every ticker's history from <paramref name="from"/> to <paramref name="to"/> is cached for contracts
    /// up to <paramref name="maxDaysToExpiry"/> days from expiry, loading what is missing, and says what the cache holds
    /// for the request. Sessions from today on are not loaded. A provider failure is a <see cref="MarketDataException"/>,
    /// and a range it stopped is left unloaded.
    /// </summary>
    public async Task<BacktestData> LoadAsync(IReadOnlyCollection<string> tickers, DateOnly from, DateOnly to,
        int maxDaysToExpiry, BacktestDataSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tickers);
        ArgumentNullException.ThrowIfNull(settings);
        Check(from, to, maxDaysToExpiry);
        var parsed = tickers.Select(Ticker.Parse).Distinct().OrderBy(t => t.Value, StringComparer.Ordinal).ToList();

        // Today's bar is still moving and a provider may not have it yet, so the last session cached is yesterday's.
        var through = Min(to, MarketDate.Of(clock.GetUtcNow()).AddDays(-1));
        var results = new List<BacktestTickerData>();
        var freshness = new List<DataFreshness>();
        foreach (var ticker in parsed)
        {
            var fromCache = through < from
                || !await LoadMissingAsync(ticker, from, through, maxDaysToExpiry, settings, cancellationToken).ConfigureAwait(false);
            var history = await ReadAsync(ticker.Value, from, to, maxDaysToExpiry, settings, cancellationToken).ConfigureAwait(false);
            freshness.Add(history.Freshness);
            results.Add(new BacktestTickerData(ticker.Value,
                history.Sessions.Count == 0 ? null : history.Sessions[0].Date,
                history.Sessions.Count == 0 ? null : history.Sessions[^1].Date,
                history.Sessions.Count, history.OptionBars.Count,
                history.OptionBars.Count(b => b.ImpliedVolatility is null), fromCache));
        }

        return new BacktestData(results, freshness.DefaultIfEmpty(DataFreshness.Simulated).Max(),
            settings.Assumptions(maxDaysToExpiry));
    }

    /// <summary>
    /// What the cache holds for one ticker's request, decided by the request alone: its sessions from
    /// <paramref name="from"/> to <paramref name="to"/>, the dividends that go ex in them, and the bars solved at the
    /// request's rate of each contract within <paramref name="maxDaysToExpiry"/> days of expiry from the first session
    /// its strike was within the band of the close. A held contract keeps its bars after the price moves away. Call
    /// <see cref="LoadAsync"/> first; this reads the cache only.
    /// </summary>
    public async Task<BacktestHistory> ReadAsync(string ticker, DateOnly from, DateOnly to, int maxDaysToExpiry,
        BacktestDataSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Check(from, to, maxDaysToExpiry);
        var underlying = Ticker.Parse(ticker).Value;
        var sessions = await db.BacktestUnderlyingBars.AsNoTracking()
            .Where(b => b.Underlying == underlying && b.Date >= from && b.Date <= to)
            .OrderBy(b => b.Date)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var dividends = await db.BacktestDividends.AsNoTracking()
            .Where(d => d.Underlying == underlying && d.ExDate >= from && d.ExDate <= to)
            .OrderBy(d => d.ExDate)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var rate = settings.RiskFreeRate;
        var cached = await db.BacktestOptionBars.AsNoTracking()
            .Where(b => b.Underlying == underlying && b.Date >= from && b.Date <= to && b.RiskFreeRate == rate
                && b.Date >= b.Expiry.AddDays(-maxDaysToExpiry))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var closes = sessions.Select(b => (b.Date, b.Close)).ToList();
        var band = settings.StrikeBandPercent / 100m;
        var bars = new List<BacktestOptionBar>();
        foreach (var contract in cached.GroupBy(b => (b.Expiry, b.Right, b.Strike)))
        {
            if (FirstInBand(closes, contract.Key.Strike, contract.Key.Expiry.AddDays(-maxDaysToExpiry), contract.Key.Expiry, band)
                is { } inBand)
            {
                bars.AddRange(contract.Where(b => b.Date >= inBand));
            }
        }

        bars.Sort((a, b) => (a.Date, a.Expiry, a.Right, a.Strike).CompareTo((b.Date, b.Expiry, b.Right, b.Strike)));
        var freshness = sessions.Select(b => b.Freshness).Concat(bars.Select(b => b.Freshness))
            .DefaultIfEmpty(DataFreshness.Simulated).Max();
        return new BacktestHistory(underlying, sessions, bars, dividends, freshness);
    }

    // Loads what one matching load does not already hold and says whether it called the provider. A range that runs on
    // past a matching load extends that load, at its settings, so each load stays one range loaded in date order and
    // every contract in the band at any session of it has its bars from then on; any other range is loaded whole.
    private async Task<bool> LoadMissingAsync(Ticker ticker, DateOnly from, DateOnly through, int maxDaysToExpiry,
        BacktestDataSettings settings, CancellationToken cancellationToken)
    {
        var matching = await db.BacktestDataLoads
            .Where(l => l.Underlying == ticker.Value && l.FirstDate <= from && l.LastDate >= from.AddDays(-1)
                && l.MaxDaysToExpiry >= maxDaysToExpiry && l.StrikeBandPercent >= settings.StrikeBandPercent
                && l.RiskFreeRate == settings.RiskFreeRate)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (matching.Any(l => l.LastDate >= through))
        {
            return false;
        }

        if (matching.MaxBy(l => l.LastDate) is { } extended)
        {
            await LoadRangeAsync(ticker, extended.FirstDate, extended.LastDate.AddDays(1), through, extended.MaxDaysToExpiry,
                settings with { StrikeBandPercent = extended.StrikeBandPercent }, extended, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await LoadRangeAsync(ticker, from, from, through, maxDaysToExpiry, settings, extended: null, cancellationToken)
                .ConfigureAwait(false);
        }

        return true;
    }

    // Loads first..last into the load that begins at scopeFirst: a contract is loaded when its strike was within the
    // band of the close at any session from scopeFirst on in its window, so one in the band before first still gets
    // its bars after it.
    private async Task LoadRangeAsync(Ticker ticker, DateOnly scopeFirst, DateOnly first, DateOnly last, int maxDaysToExpiry,
        BacktestDataSettings settings, BacktestDataLoad? extended, CancellationToken cancellationToken)
    {
        var lastExpiry = last.AddDays(maxDaysToExpiry);
        var stock = (await market.GetDailyBarsAsync(ticker, first, last, cancellationToken).ConfigureAwait(false))
            .Where(b => b.Date >= first && b.Date <= last).ToList();
        var actions = await market.GetCorporateActionsAsync(ticker, first, lastExpiry, cancellationToken).ConfigureAwait(false);
        var contracts = await market.GetOptionContractsAsync(ticker, first, lastExpiry, cancellationToken).ConfigureAwait(false);
        var freshness = new List<ProviderFreshness>(stock.Select(b => b.Provenance.Freshness));

        // Bars and dividends do not depend on the settings, so one already cached by another load is kept.
        var cachedSessions = await db.BacktestUnderlyingBars.AsNoTracking()
            .Where(b => b.Underlying == ticker.Value && b.Date >= scopeFirst && b.Date <= last)
            .Select(b => new { b.Date, b.Close })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var cachedDates = cachedSessions.Select(b => b.Date).ToHashSet();
        db.BacktestUnderlyingBars.AddRange(stock.Where(b => !cachedDates.Contains(b.Date)).Select(b => new BacktestUnderlyingBar
        {
            Underlying = ticker.Value,
            Date = b.Date,
            Open = b.Open,
            High = b.High,
            Low = b.Low,
            Close = b.Close,
            Freshness = Freshness(b.Provenance.Freshness),
        }));
        var closes = cachedSessions.Where(b => b.Date < first).Select(b => (b.Date, b.Close))
            .Concat(stock.Select(b => (b.Date, b.Close)))
            .OrderBy(b => b.Date)
            .ToList();
        var closeOn = stock.ToDictionary(b => b.Date, b => b.Close);

        // Every dividend announced counts in the IVs, but only one that has gone ex is kept: a later one may yet change.
        var cachedDividends = await db.BacktestDividends.AsNoTracking()
            .Where(d => d.Underlying == ticker.Value)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var cachedExDates = cachedDividends.Select(d => d.ExDate).ToHashSet();
        var announced = actions.Dividends
            .GroupBy(d => d.ExDate)
            .Where(g => !cachedExDates.Contains(g.Key))
            .Select(g => new BacktestDividend { Underlying = ticker.Value, ExDate = g.Key, Cash = g.Sum(d => d.CashPerShare) })
            .ToList();
        db.BacktestDividends.AddRange(announced.Where(d => d.ExDate <= last));
        var dividends = cachedDividends.Concat(announced).Select(d => new ExDividend(d.ExDate, d.Cash)).ToList();

        // A bar loaded again is solved again and replaced, and carries the rate it was solved at.
        var cachedBars = await db.BacktestOptionBars
            .Where(b => b.Underlying == ticker.Value && b.Date >= first && b.Date <= last)
            .ToDictionaryAsync(b => (b.Expiry, b.Right, b.Strike, b.Date), cancellationToken).ConfigureAwait(false);
        var band = settings.StrikeBandPercent / 100m;
        var rate = (double)settings.RiskFreeRate;
        int contractCount = 0, barCount = 0, unknownCount = 0;

        foreach (var contract in contracts)
        {
            var windowFirst = contract.Expiry.AddDays(-maxDaysToExpiry);
            if (FirstInBand(closes, contract.Strike, Max(scopeFirst, windowFirst), Min(last, contract.Expiry), band) is not { } inBand)
            {
                continue;
            }

            var barsFirst = Max(Max(first, windowFirst), inBand);
            var barsLast = Min(last, contract.Expiry);
            var bars = await market.GetOptionBarsAsync(contract.Symbol, barsFirst, barsLast, cancellationToken).ConfigureAwait(false);
            contractCount++;
            var right = contract.Right == ProviderRight.Put ? CoreRight.Put : CoreRight.Call;
            foreach (var bar in bars.Where(b => b.Date >= barsFirst && b.Date <= barsLast))
            {
                if (!closeOn.TryGetValue(bar.Date, out var underlyingClose))
                {
                    continue; // no underlying session to solve against
                }

                var greeks = BarGreeks.Solve(
                    new OptionDay(right, contract.Strike, contract.Expiry, bar.Date, bar.Close, bar.TradeCount, underlyingClose),
                    rate, dividends);
                var key = (contract.Expiry, right, contract.Strike, bar.Date);
                if (!cachedBars.TryGetValue(key, out var row))
                {
                    row = new BacktestOptionBar
                    {
                        Underlying = ticker.Value,
                        Expiry = contract.Expiry,
                        Right = right,
                        Strike = contract.Strike,
                        Date = bar.Date,
                    };
                    db.BacktestOptionBars.Add(row);
                    cachedBars[key] = row;
                }

                row.Close = bar.Close;
                row.Volume = bar.Volume;
                row.TradeCount = bar.TradeCount;
                row.UnderlyingClose = underlyingClose;
                row.RiskFreeRate = settings.RiskFreeRate;
                row.ImpliedVolatility = greeks.ImpliedVolatility;
                row.Delta = greeks.Delta;
                row.Freshness = Freshness(bar.Provenance.Freshness);
                freshness.Add(bar.Provenance.Freshness);
                barCount++;
                if (greeks.ImpliedVolatility is null)
                {
                    unknownCount++;
                }
            }
        }

        // A load this one covers no longer needs to be kept, and one at another rate no longer describes the bars it
        // overlaps. Their bars that this load did not replace stay, carrying their own rate, and are read only by a
        // request their own range and settings answer, which is then loaded again.
        var superseded = await db.BacktestDataLoads
            .Where(l => l.Underlying == ticker.Value && l.LastDate >= first && l.FirstDate <= last
                && ((l.MaxDaysToExpiry <= maxDaysToExpiry && l.StrikeBandPercent <= settings.StrikeBandPercent)
                    || l.RiskFreeRate != settings.RiskFreeRate))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        db.BacktestDataLoads.RemoveRange(superseded);
        var loadFreshness = freshness.Select(Freshness).DefaultIfEmpty(DataFreshness.Simulated).Max();
        if (extended is not null)
        {
            db.BacktestDataLoads.Remove(extended);
            loadFreshness = loadFreshness > extended.Freshness ? loadFreshness : extended.Freshness;
        }

        db.BacktestDataLoads.Add(new BacktestDataLoad
        {
            Underlying = ticker.Value,
            FirstDate = scopeFirst,
            LastDate = last,
            MaxDaysToExpiry = maxDaysToExpiry,
            StrikeBandPercent = settings.StrikeBandPercent,
            RiskFreeRate = settings.RiskFreeRate,
            LoadedAt = clock.GetUtcNow().ToUniversalTime(),
            Freshness = loadFreshness,
            ContractCount = contractCount + (extended?.ContractCount ?? 0),
            OptionBarCount = barCount + (extended?.OptionBarCount ?? 0),
            UnknownCount = unknownCount + (extended?.UnknownCount ?? 0),
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        LogLoaded(logger, first, last, contractCount, barCount, unknownCount);
    }

    // The first session from first to last whose close the strike is within the band of; null when there is none.
    private static DateOnly? FirstInBand(IReadOnlyList<(DateOnly Date, decimal Close)> closes, decimal strike,
        DateOnly first, DateOnly last, decimal band)
    {
        foreach (var (date, close) in closes)
        {
            if (date > last)
            {
                break;
            }

            if (date >= first && Math.Abs(strike - close) <= close * band)
            {
                return date;
            }
        }

        return null;
    }

    private static void Check(DateOnly from, DateOnly to, int maxDaysToExpiry)
    {
        if (from > to)
        {
            throw new ArgumentException("Validation: the first date is after the last.", nameof(from));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDaysToExpiry);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxDaysToExpiry, MaxDaysToExpiryLimit);
    }

    // Live < Delayed < Simulated, so Max is the least live.
    private static DataFreshness Freshness(ProviderFreshness freshness) => freshness switch
    {
        ProviderFreshness.Live => DataFreshness.Live,
        ProviderFreshness.Delayed => DataFreshness.Delayed,
        _ => DataFreshness.Simulated,
    };

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Backtest data: loaded {First} to {Last}, {Contracts} contracts, {Bars} option bars, {Unknown} without IV.")]
    private static partial void LogLoaded(ILogger logger, DateOnly first, DateOnly last, int contracts, int bars, int unknown);
}
