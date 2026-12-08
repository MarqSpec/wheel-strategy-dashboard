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
/// Loads the backtest's market data once and caches it (FR-13.1): each ticker's daily bars, its cash dividends, and the
/// daily bars of every contract that could be held in the range, each with its IV and delta solved by
/// <see cref="BarGreeks"/>. A request reads the cache wherever a load of the same feed and rate, with the same or wider
/// band and days to expiry, already covers the date, and calls the provider only for the gaps before, between and after
/// those loads, and for the bars a contract the request holds across two such loads is still missing. A read of one
/// request matches loading that request on its own, for its feed and rate (D-21), because loads of one ticker run one
/// at a time and <see cref="BacktestData.Histories"/> is read before the next one starts. Today's
/// session is never cached, since its bar is not final. It reads the market and nothing else (D-8).
/// </summary>
public sealed partial class BacktestDataLoader(
    WheelDbContext db, IMarketDataProvider market, TimeProvider clock, ILogger<BacktestDataLoader> logger)
    : IBacktestCachePurge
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
        Check(from, to, maxDaysToExpiry, settings);
        var parsed = tickers.Select(Ticker.Parse).Distinct().OrderBy(t => t.Value, StringComparer.Ordinal).ToList();

        // Today's bar is still moving and a provider may not have it yet, so the last session cached is yesterday's.
        var through = Min(to, MarketDate.Of(clock.GetUtcNow()).AddDays(-1));
        var results = new List<BacktestTickerData>();
        var histories = new List<BacktestHistory>();
        var freshness = new List<DataFreshness>();
        foreach (var ticker in parsed)
        {
            // From its first read of the cache to its read of the result, a load holds the ticker, so another load of
            // it, in this process or another, at another rate cannot rewrite the bars it read in between.
            await using var held = await HoldTickerAsync(ticker, cancellationToken).ConfigureAwait(false);

            // The gaps first, then the bars a contract carried across two loads still misses.
            var fetched = from <= through
                && await LoadMissingAsync(ticker, from, through, maxDaysToExpiry, settings, cancellationToken).ConfigureAwait(false);
            var filled = from <= through
                && await FillCarriedAsync(ticker, from, through, maxDaysToExpiry, settings, cancellationToken).ConfigureAwait(false);
            var fromCache = !fetched && !filled;
            var history = await ReadAsync(ticker.Value, from, to, maxDaysToExpiry, settings, cancellationToken).ConfigureAwait(false);
            histories.Add(history);
            freshness.Add(history.Freshness);
            results.Add(new BacktestTickerData(ticker.Value,
                history.Sessions.Count == 0 ? null : history.Sessions[0].Date,
                history.Sessions.Count == 0 ? null : history.Sessions[^1].Date,
                history.Sessions.Count, history.OptionBars.Count,
                history.OptionBars.Count(b => b.ImpliedVolatility is null), fromCache));
        }

        return new BacktestData(results, freshness.DefaultIfEmpty(DataFreshness.Simulated).Max(),
            settings.Assumptions(maxDaysToExpiry))
        {
            Histories = histories,
        };
    }

    // One option bar is stored per contract, session and feed, at whichever rate solved it last, so a load at one rate
    // rewrites the bars another load at another rate has just checked or is about to read. Loads of one ticker
    // therefore run one at a time: each holds a session-level advisory lock, in a key space of its own so History's
    // and the scanner's short writes under the ticker's transaction lock do not wait for a provider call. The
    // connection stays open, and the lock held, until the load has read its result.
    private async Task<TickerLoadLock> HoldTickerAsync(Ticker ticker, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await db.Database.ExecuteSqlAsync(
                $"""SELECT pg_advisory_lock(hashtext('backtest-load'), hashtext({ticker.Value}))""", cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            await db.Database.CloseConnectionAsync().ConfigureAwait(false);
            throw;
        }

        return new TickerLoadLock(db, ticker.Value);
    }

    private sealed class TickerLoadLock(WheelDbContext db, string ticker) : IAsyncDisposable
    {
        // Unlocked even when the load was cancelled; closing the connection would release it anyway, but a pooled
        // connection is not closed.
        public async ValueTask DisposeAsync()
        {
            try
            {
                await db.Database.ExecuteSqlAsync(
                    $"""SELECT pg_advisory_unlock(hashtext('backtest-load'), hashtext({ticker}))""", CancellationToken.None)
                    .ConfigureAwait(false);
            }
            finally
            {
                await db.Database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }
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
        Check(from, to, maxDaysToExpiry, settings);
        var underlying = Ticker.Parse(ticker).Value;
        var feed = settings.Feed;
        var sessions = await db.BacktestUnderlyingBars.AsNoTracking()
            .Where(b => b.Underlying == underlying && b.Feed == feed && b.Date >= from && b.Date <= to)
            .OrderBy(b => b.Date)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var dividends = await db.BacktestDividends.AsNoTracking()
            .Where(d => d.Underlying == underlying && d.Feed == feed && d.ExDate >= from && d.ExDate <= to)
            .OrderBy(d => d.ExDate)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var rate = settings.RiskFreeRate;
        var cached = await db.BacktestOptionBars.AsNoTracking()
            .Where(b => b.Underlying == underlying && b.Feed == feed && !b.NoTrade && b.Date >= from && b.Date <= to
                && b.RiskFreeRate == rate && b.Date >= b.Expiry.AddDays(-maxDaysToExpiry))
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

    // Subtracts every matching load from the request and calls the provider only for the gaps. Coverage is written
    // in the same transaction as the bars, after the provider has answered, so a failure leaves the range unloaded.
    private async Task<bool> LoadMissingAsync(Ticker ticker, DateOnly from, DateOnly through, int maxDaysToExpiry,
        BacktestDataSettings settings, CancellationToken cancellationToken)
    {
        var matching = await Matching(ticker, maxDaysToExpiry, settings).AsNoTracking()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var covered = matching.Where(l => l.LastDate >= from && l.FirstDate <= through).ToList();
        var gaps = MissingIntervals(from, through, covered.Select(l => (l.FirstDate, l.LastDate)));
        if (gaps.Count == 0)
        {
            return false;
        }

        // One block for every gap: the request plus every matching load chained to it, in both directions.
        // Earlier gaps of this same call are not in the database yet, so their closes are carried forward.
        var (scopeFirst, scopeLast) = CoverageBlock(from, through, matching);
        var priorCloses = new List<(DateOnly Date, decimal Close)>();
        var fetched = new List<FetchedInterval>(gaps.Count);
        foreach (var (first, last) in gaps)
        {
            var interval = await FetchIntervalAsync(
                ticker, scopeFirst, scopeLast, first, last, maxDaysToExpiry, settings, priorCloses, cancellationToken)
                .ConfigureAwait(false);
            fetched.Add(interval);
            priorCloses.AddRange(interval.Sessions.Select(bar => (bar.Date, bar.Close)));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlAsync(
            $"""SELECT pg_advisory_xact_lock(hashtext({ticker.Value}))""", cancellationToken).ConfigureAwait(false);
        foreach (var interval in fetched)
        {
            await UpsertIntervalAsync(interval, cancellationToken).ConfigureAwait(false);
        }

        var current = await Matching(ticker, maxDaysToExpiry, settings).AsNoTracking()
            .Where(l => l.LastDate >= from && l.FirstDate <= through)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var still = MissingIntervals(from, through, current.Select(l => (l.FirstDate, l.LastDate)));
        if (still.Count > 0)
        {
            await RecordCoverageAsync(ticker, maxDaysToExpiry, settings, fetched, still, cancellationToken).ConfigureAwait(false);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private IQueryable<BacktestDataLoad> Matching(Ticker ticker, int maxDaysToExpiry, BacktestDataSettings settings) =>
        db.BacktestDataLoads.Where(l => l.Underlying == ticker.Value && l.Feed == settings.Feed
            && l.RiskFreeRate == settings.RiskFreeRate && l.MaxDaysToExpiry >= maxDaysToExpiry
            && l.StrikeBandPercent >= settings.StrikeBandPercent);

    // Reads one missing interval from the provider. A contract in the band on an earlier covered session keeps its
    // bars here, so the closes from that session on are part of the band check.
    private async Task<FetchedInterval> FetchIntervalAsync(Ticker ticker, DateOnly scopeFirst, DateOnly scopeLast, DateOnly first,
        DateOnly last, int maxDaysToExpiry, BacktestDataSettings settings,
        IReadOnlyList<(DateOnly Date, decimal Close)> priorCloses, CancellationToken cancellationToken)
    {
        // Listed contracts expire by last + the days to expiry, and stored dividends are read without a date
        // limit, so corporate actions use that same end.
        var listTo = last.AddDays(maxDaysToExpiry);
        var stock = LastPerSession(await market.GetDailyBarsAsync(ticker, first, last, cancellationToken).ConfigureAwait(false))
            .Where(b => b.Date >= first && b.Date <= last).ToList();
        var actions = await market.GetCorporateActionsAsync(ticker, first, listTo, cancellationToken).ConfigureAwait(false);
        var contracts = await market.GetOptionContractsAsync(ticker, first, listTo, cancellationToken).ConfigureAwait(false);
        var freshness = stock.Select(b => Freshness(b.Provenance.Freshness)).ToList();

        var cachedSessions = await db.BacktestUnderlyingBars.AsNoTracking()
            .Where(b => b.Underlying == ticker.Value && b.Feed == settings.Feed && b.Date >= scopeFirst && b.Date <= scopeLast && (b.Date < first || b.Date > last))
            .Select(b => new { b.Date, b.Close })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var closes = priorCloses
            .Concat(cachedSessions.Select(b => (b.Date, b.Close)))
            .Concat(stock.Select(b => (b.Date, b.Close)))
            .GroupBy(b => b.Date)
            .Select(g => g.Last())
            .OrderBy(b => b.Date)
            .ToList();
        var closeOn = stock.ToDictionary(b => b.Date, b => b.Close);
        foreach (var session in cachedSessions)
        {
            closeOn[session.Date] = session.Close;
        }

        var storedBars = (await db.BacktestOptionBars.AsNoTracking()
            .Where(b => b.Underlying == ticker.Value && b.Feed == settings.Feed && b.RiskFreeRate == settings.RiskFreeRate
                && b.Date >= scopeFirst && b.Date <= scopeLast)
            .Select(b => new { b.Expiry, b.Right, b.Strike, b.Date })
            .ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(b => (b.Expiry, b.Right, b.Strike, b.Date))
            .ToHashSet();

        var (dividends, announced) = await DividendsAsync(ticker, settings, actions, cancellationToken).ConfigureAwait(false);

        var band = settings.StrikeBandPercent / 100m;
        var optionBars = new List<BacktestOptionBar>();
        var contractCount = 0;
        foreach (var contract in contracts)
        {
            var windowFirst = contract.Expiry.AddDays(-maxDaysToExpiry);
            var right = contract.Right == ProviderRight.Put ? CoreRight.Put : CoreRight.Call;
            if (FirstInBand(closes, contract.Strike, Max(scopeFirst, windowFirst), Min(scopeLast, contract.Expiry), band) is not { } inBand
                || inBand > last)
            {
                continue;
            }

            var barsFirst = Max(Max(first, windowFirst), inBand);
            var barsLast = Min(scopeLast, contract.Expiry);
            var ranges = MissingBarRanges(barsFirst, barsLast, closeOn, storedBars, (contract.Expiry, right, contract.Strike));
            if (ranges.Count == 0)
            {
                continue;
            }

            contractCount++;
            foreach (var (rangeFirst, rangeLast) in ranges)
            {
                var bars = await SolveBarsAsync(ticker, contract.Symbol, right, rangeFirst, rangeLast, closeOn, dividends,
                    settings, cancellationToken).ConfigureAwait(false);
                optionBars.AddRange(bars);
                freshness.AddRange(bars.Where(b => !b.NoTrade).Select(b => b.Freshness));
            }
        }

        // One row per session. A provider that repeats a bar would make the insert name that key twice, and the
        // coverage count has to be the row that is kept: the last one in the provider's order.
        optionBars = optionBars
            .GroupBy(b => (b.Expiry, b.Right, b.Strike, b.Date))
            .Select(g => g.Last())
            .ToList();
        var unknownCount = optionBars.Count(b => !b.NoTrade && b.ImpliedVolatility is null);

        return new FetchedInterval(
            first, last,
            stock.Select(b => new BacktestUnderlyingBar
            {
                Underlying = ticker.Value,
                Date = b.Date,
                Open = b.Open,
                High = b.High,
                Low = b.Low,
                Close = b.Close,
                Freshness = Freshness(b.Provenance.Freshness),
                Feed = settings.Feed,
            }).ToList(),
            announced.Where(d => d.ExDate <= last).ToList(),
            optionBars,
            contractCount,
            unknownCount,
            freshness.DefaultIfEmpty(DataFreshness.Simulated).Max());
    }

    // Inserts what this interval read. A stored underlying bar or dividend is kept. An option bar is replaced only
    // when this interval solved it again, which is a different rate; a day with no trade is stored so it is not reread.
    private async Task UpsertIntervalAsync(FetchedInterval interval, CancellationToken cancellationToken)
    {
        await InsertUnderlyingAsync(interval.Sessions, cancellationToken).ConfigureAwait(false);
        await InsertDividendsAsync(interval.Dividends, cancellationToken).ConfigureAwait(false);
        await InsertOptionBarsAsync(interval.OptionBars, cancellationToken).ConfigureAwait(false);
        LogLoaded(logger, interval.First, interval.Last, interval.ContractCount, interval.OptionBars.Count, interval.UnknownCount);
    }

    // One statement per table. A row already stored is kept for underlying bars and dividends. An option bar is
    // replaced when this interval solved it again.
    private async Task InsertUnderlyingAsync(List<BacktestUnderlyingBar> bars, CancellationToken cancellationToken)
    {
        if (bars.Count == 0)
        {
            return;
        }

        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "BacktestUnderlyingBar"
                ("Underlying", "Date", "Open", "High", "Low", "Close", "Freshness", "Feed")
            SELECT u, d, o, h, l, c, f, feed
            FROM unnest(
                {bars.Select(b => b.Underlying).ToArray()},
                {bars.Select(b => b.Date).ToArray()},
                {bars.Select(b => b.Open).ToArray()},
                {bars.Select(b => b.High).ToArray()},
                {bars.Select(b => b.Low).ToArray()},
                {bars.Select(b => b.Close).ToArray()},
                {bars.Select(b => b.Freshness.ToString()).ToArray()},
                {bars.Select(b => b.Feed).ToArray()})
                AS t(u, d, o, h, l, c, f, feed)
            ON CONFLICT ("Underlying", "Date", "Feed") DO NOTHING
            """, cancellationToken).ConfigureAwait(false);
    }

    private async Task InsertDividendsAsync(List<BacktestDividend> dividends, CancellationToken cancellationToken)
    {
        if (dividends.Count == 0)
        {
            return;
        }

        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "BacktestDividend" ("Underlying", "ExDate", "Cash", "Feed")
            SELECT u, d, c, feed
            FROM unnest(
                {dividends.Select(d => d.Underlying).ToArray()},
                {dividends.Select(d => d.ExDate).ToArray()},
                {dividends.Select(d => d.Cash).ToArray()},
                {dividends.Select(d => d.Feed).ToArray()})
                AS t(u, d, c, feed)
            ON CONFLICT ("Underlying", "ExDate", "Feed") DO NOTHING
            """, cancellationToken).ConfigureAwait(false);
    }

    private async Task InsertOptionBarsAsync(List<BacktestOptionBar> bars, CancellationToken cancellationToken, bool replace = true)
    {
        if (bars.Count == 0)
        {
            return;
        }

        if (!replace)
        {
            await InsertOptionBarsUnlessStoredAsync(bars, cancellationToken).ConfigureAwait(false);
            return;
        }

        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "BacktestOptionBar"
                ("Underlying", "Expiry", "Right", "Strike", "Date", "Close", "Volume", "TradeCount",
                 "UnderlyingClose", "RiskFreeRate", "ImpliedVolatility", "Delta", "Freshness", "Feed", "NoTrade")
            SELECT u, e, r, s, d, c, v, n, uc, rate, iv, delta, f, feed, quiet
            FROM unnest(
                {bars.Select(b => b.Underlying).ToArray()},
                {bars.Select(b => b.Expiry).ToArray()},
                {bars.Select(b => b.Right.ToString()).ToArray()},
                {bars.Select(b => b.Strike).ToArray()},
                {bars.Select(b => b.Date).ToArray()},
                {bars.Select(b => b.Close).ToArray()},
                {bars.Select(b => b.Volume).ToArray()},
                {bars.Select(b => b.TradeCount).ToArray()},
                {bars.Select(b => b.UnderlyingClose).ToArray()},
                {bars.Select(b => b.RiskFreeRate).ToArray()},
                {bars.Select(b => b.ImpliedVolatility).ToArray()},
                {bars.Select(b => b.Delta).ToArray()},
                {bars.Select(b => b.Freshness.ToString()).ToArray()},
                {bars.Select(b => b.Feed).ToArray()},
                {bars.Select(b => b.NoTrade).ToArray()})
                AS t(u, e, r, s, d, c, v, n, uc, rate, iv, delta, f, feed, quiet)
            ON CONFLICT ("Underlying", "Expiry", "Right", "Strike", "Date", "Feed") DO UPDATE SET
                "Close" = EXCLUDED."Close",
                "Volume" = EXCLUDED."Volume",
                "TradeCount" = EXCLUDED."TradeCount",
                "UnderlyingClose" = EXCLUDED."UnderlyingClose",
                "RiskFreeRate" = EXCLUDED."RiskFreeRate",
                "ImpliedVolatility" = EXCLUDED."ImpliedVolatility",
                "Delta" = EXCLUDED."Delta",
                "Freshness" = EXCLUDED."Freshness",
                "NoTrade" = EXCLUDED."NoTrade"
            """, cancellationToken).ConfigureAwait(false);
    }

    // Merges the gaps still uncovered with the loads of these exact settings. A narrower load at the same rate stays:
    // its bars were not rewritten. A load at another rate is cut back to the dates this gap did not solve.
    private async Task RecordCoverageAsync(Ticker ticker, int maxDaysToExpiry, BacktestDataSettings settings,
        List<FetchedInterval> fetched, List<(DateOnly First, DateOnly Last)> still, CancellationToken cancellationToken)
    {
        var claimed = still
            .Where(gap => fetched.Any(interval => interval.First <= gap.First && interval.Last >= gap.Last))
            .ToList();
        if (claimed.Count == 0)
        {
            return;
        }

        var earliest = claimed.Min(gap => gap.First);
        var latest = claimed.Max(gap => gap.Last);
        var overlapping = await db.BacktestDataLoads
            .Where(l => l.Underlying == ticker.Value && l.Feed == settings.Feed && l.LastDate >= earliest && l.FirstDate <= latest)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        // A sessions-only load (no rate) claims no option bars, so a backtest leaves it whole.
        var otherRate = overlapping.Where(l => l.RiskFreeRate is { } rate && rate != settings.RiskFreeRate
            && claimed.Any(gap => l.LastDate >= gap.First && l.FirstDate <= gap.Last)).ToList();
        TrimOtherRates(otherRate, claimed);

        var exact = await db.BacktestDataLoads
            .Where(l => l.Underlying == ticker.Value && l.Feed == settings.Feed && l.RiskFreeRate == settings.RiskFreeRate
                && l.MaxDaysToExpiry == maxDaysToExpiry && l.StrikeBandPercent == settings.StrikeBandPercent)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var pieces = exact.Select(l => new CoverageSpan(l.FirstDate, l.LastDate, l.ContractCount, l.OptionBarCount, l.UnknownCount, l.Freshness))
            .Concat(claimed.Select(gap =>
            {
                var interval = fetched.Single(item => item.First <= gap.First && item.Last >= gap.Last);
                return new CoverageSpan(gap.First, gap.Last, interval.ContractCount, interval.OptionBars.Count, interval.UnknownCount, interval.Freshness);
            }))
            .ToList();
        db.BacktestDataLoads.RemoveRange(exact);
        var loadedAt = clock.GetUtcNow().ToUniversalTime();
        foreach (var span in MergeSpans(pieces))
        {
            db.BacktestDataLoads.Add(new BacktestDataLoad
            {
                Underlying = ticker.Value,
                FirstDate = span.First,
                LastDate = span.Last,
                MaxDaysToExpiry = maxDaysToExpiry,
                StrikeBandPercent = settings.StrikeBandPercent,
                RiskFreeRate = settings.RiskFreeRate,
                Feed = settings.Feed,
                LoadedAt = loadedAt,
                Freshness = span.Freshness,
                ContractCount = span.Contracts,
                OptionBarCount = span.Bars,
                UnknownCount = span.Unknown,
            });
        }
    }

    // Sessions in the span that have a close and no stored bar, as contiguous ranges.
    private static List<(DateOnly First, DateOnly Last)> MissingBarRanges(DateOnly first, DateOnly last,
        Dictionary<DateOnly, decimal> closeOn, HashSet<(DateOnly Expiry, CoreRight Right, decimal Strike, DateOnly Date)> stored,
        (DateOnly Expiry, CoreRight Right, decimal Strike) contract)
    {
        var ranges = new List<(DateOnly First, DateOnly Last)>();
        DateOnly? start = null;
        DateOnly previous = first;
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            var missing = closeOn.ContainsKey(day) && !stored.Contains((contract.Expiry, contract.Right, contract.Strike, day));
            if (missing && start is null)
            {
                start = day;
            }
            else if (!missing && start is { } open)
            {
                ranges.Add((open, previous));
                start = null;
            }

            previous = day;
        }

        if (start is { } pending)
        {
            ranges.Add((pending, previous));
        }

        return ranges;
    }

    // The request plus every matching load that touches that block, walked out in both directions.
    private static (DateOnly First, DateOnly Last) CoverageBlock(DateOnly from, DateOnly through, IReadOnlyList<BacktestDataLoad> loads)
    {
        var first = from;
        var last = through;
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var load in loads)
            {
                if (load.LastDate < first.AddDays(-1) || load.FirstDate > last.AddDays(1))
                {
                    continue;
                }

                if (load.FirstDate < first)
                {
                    first = load.FirstDate;
                    changed = true;
                }

                if (load.LastDate > last)
                {
                    last = load.LastDate;
                    changed = true;
                }
            }
        }

        return (first, last);
    }

    // Cuts an other-rate load back to the dates this request did not solve. The whole row is not dropped.
    private void TrimOtherRates(List<BacktestDataLoad> loads, List<(DateOnly First, DateOnly Last)> claimed)
    {
        foreach (var load in loads)
        {
            var remain = MissingIntervals(load.FirstDate, load.LastDate, claimed);
            db.BacktestDataLoads.Remove(load);
            var keepStats = true;
            foreach (var (first, last) in remain)
            {
                db.BacktestDataLoads.Add(new BacktestDataLoad
                {
                    Underlying = load.Underlying,
                    FirstDate = first,
                    LastDate = last,
                    MaxDaysToExpiry = load.MaxDaysToExpiry,
                    StrikeBandPercent = load.StrikeBandPercent,
                    RiskFreeRate = load.RiskFreeRate,
                    Feed = load.Feed,
                    LoadedAt = load.LoadedAt,
                    Freshness = load.Freshness,
                    ContractCount = keepStats ? load.ContractCount : 0,
                    OptionBarCount = keepStats ? load.OptionBarCount : 0,
                    UnknownCount = keepStats ? load.UnknownCount : 0,
                });
                keepStats = false;
            }
        }
    }

    // The dates in [from, through] that no covered range includes. Covered ranges are inclusive.
    private static List<(DateOnly First, DateOnly Last)> MissingIntervals(DateOnly from, DateOnly through,
        IEnumerable<(DateOnly First, DateOnly Last)> covered)
    {
        var merged = MergeSpans(covered.Select(range => new CoverageSpan(range.First, range.Last, 0, 0, 0, DataFreshness.Simulated))
            .Where(range => range.Last >= from && range.First <= through)
            .Select(range => range with { First = Max(range.First, from), Last = Min(range.Last, through) }));
        var gaps = new List<(DateOnly First, DateOnly Last)>();
        var cursor = from;
        foreach (var range in merged)
        {
            if (cursor < range.First)
            {
                gaps.Add((cursor, range.First.AddDays(-1)));
            }

            var next = range.Last.AddDays(1);
            if (next > cursor)
            {
                cursor = next;
            }
        }

        if (cursor <= through)
        {
            gaps.Add((cursor, through));
        }

        return gaps;
    }

    private static List<CoverageSpan> MergeSpans(IEnumerable<CoverageSpan> spans)
    {
        var ordered = spans.OrderBy(span => span.First).ThenBy(span => span.Last).ToList();
        var merged = new List<CoverageSpan>();
        foreach (var span in ordered)
        {
            if (span.First > span.Last)
            {
                continue;
            }

            if (merged.Count == 0 || span.First > merged[^1].Last.AddDays(1))
            {
                merged.Add(span);
                continue;
            }

            var previous = merged[^1];
            merged[^1] = previous with
            {
                Last = Max(previous.Last, span.Last),
                Contracts = previous.Contracts + span.Contracts,
                Bars = previous.Bars + span.Bars,
                Unknown = previous.Unknown + span.Unknown,
                Freshness = previous.Freshness > span.Freshness ? previous.Freshness : span.Freshness,
            };
        }

        return merged;
    }

    private sealed record FetchedInterval(
        DateOnly First,
        DateOnly Last,
        List<BacktestUnderlyingBar> Sessions,
        List<BacktestDividend> Dividends,
        List<BacktestOptionBar> OptionBars,
        int ContractCount,
        int UnknownCount,
        DataFreshness Freshness);

    private readonly record struct CoverageSpan(
        DateOnly First, DateOnly Last, int Contracts, int Bars, int Unknown, DataFreshness Freshness);

    // One bar per session, the last in the provider's order, as for option bars: a provider that repeats a session
    // must not abort the load, and the close the bars are solved with must be the one stored.
    private static IEnumerable<DailyBar> LastPerSession(IEnumerable<DailyBar> bars) =>
        bars.GroupBy(b => b.Date).Select(g => g.Last());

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

    private static void Check(DateOnly from, DateOnly to, int maxDaysToExpiry, BacktestDataSettings settings)
    {
        if (from > to)
        {
            throw new ArgumentException("Validation: the first date is after the last.", nameof(from));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDaysToExpiry);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxDaysToExpiry, MaxDaysToExpiryLimit);
        if (string.IsNullOrWhiteSpace(settings.Feed) || settings.Feed.Length > 32)
        {
            throw new ArgumentException("Validation: the feed is empty or longer than 32 characters.", nameof(settings));
        }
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
