using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Providers;
using Microsoft.EntityFrameworkCore;
using CoreRight = MarqSpec.WheelStrategyDashboard.Core.Wheel.OptionRight;
using ProviderFreshness = MarqSpec.WheelStrategyDashboard.Providers.Freshness;
using ProviderRight = MarqSpec.WheelStrategyDashboard.Providers.OptionRight;

namespace MarqSpec.WheelStrategyDashboard.Core.Backtest;

// reference: REQUIREMENTS.md FR-12, FR-13.1, D-21;
public sealed partial class BacktestDataLoader
{
    /// <summary>
    /// The underlying's completed daily bars from <paramref name="from"/> to <paramref name="to"/> for
    /// <paramref name="feed"/>, filled through the cache. A session on today's New York date, or later, is read from
    /// the provider and not stored.
    /// </summary>
    public async Task<IReadOnlyList<DailyBar>> ReadDailyBarsAsync(Ticker ticker, DateOnly from, DateOnly to, string feed,
        CancellationToken cancellationToken)
    {
        CheckFeed(feed);
        if (from > to)
        {
            throw new ArgumentException("Validation: the range is reversed.", nameof(to));
        }

        var today = MarketDate.Of(clock.GetUtcNow());
        var through = Min(to, today.AddDays(-1));
        if (from <= through)
        {
            await EnsureUnderlyingAsync(ticker, from, through, feed, cancellationToken).ConfigureAwait(false);
        }

        var cached = through < from
            ? []
            : await db.BacktestUnderlyingBars.AsNoTracking()
                .Where(b => b.Underlying == ticker.Value && b.Feed == feed && b.Date >= from && b.Date <= through)
                .OrderBy(b => b.Date)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        var bars = cached.Select(b => new DailyBar(
            ticker, b.Date, b.Open, b.High, b.Low, b.Close, 0,
            new Provenance("cache", ToProvider(b.Freshness), clock.GetUtcNow()))).ToList();

        if (to >= today)
        {
            var liveFrom = Max(from, today);
            var live = await market.GetDailyBarsAsync(ticker, liveFrom, to, cancellationToken).ConfigureAwait(false);
            bars.AddRange(live.Where(b => b.Date >= liveFrom && b.Date <= to));
        }

        return bars;
    }

    /// <summary>
    /// One contract's completed daily bars from <paramref name="from"/> to <paramref name="to"/> for
    /// <paramref name="feed"/>, filled through the cache. A day with no trade has no bar. Today's session is read
    /// from the provider and not stored.
    /// </summary>
    public async Task<IReadOnlyList<OptionBar>> ReadOptionBarsAsync(OptionSymbol contract, DateOnly from, DateOnly to,
        string feed, CancellationToken cancellationToken)
    {
        CheckFeed(feed);
        if (from > to)
        {
            throw new ArgumentException("Validation: the range is reversed.", nameof(to));
        }

        var ticker = Ticker.Parse(contract.Root);
        var today = MarketDate.Of(clock.GetUtcNow());
        var through = Min(to, today.AddDays(-1));
        if (from <= through)
        {
            await EnsureContractAsync(contract, ticker, from, through, feed, cancellationToken).ConfigureAwait(false);
        }

        var right = contract.Right == ProviderRight.Put ? CoreRight.Put : CoreRight.Call;
        var cached = through < from
            ? []
            : await db.BacktestOptionBars.AsNoTracking()
                .Where(b => b.Underlying == ticker.Value && b.Feed == feed && !b.NoTrade
                    && b.Expiry == contract.Expiry && b.Right == right && b.Strike == contract.Strike
                    && b.Date >= from && b.Date <= through)
                .OrderBy(b => b.Date)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        var bars = cached.Select(b => new OptionBar(
            contract, b.Date, b.Close, b.Close, b.Close, b.Close, b.Volume, b.TradeCount,
            new Provenance("cache", ToProvider(b.Freshness), clock.GetUtcNow()))).ToList();

        if (to >= today)
        {
            var liveFrom = Max(from, today);
            var live = await market.GetOptionBarsAsync(contract, liveFrom, to, cancellationToken).ConfigureAwait(false);
            bars.AddRange(live.Where(b => b.Date >= liveFrom && b.Date <= to));
        }

        return bars;
    }

    /// <summary>
    /// Deletes cached bars, option bars and dividends dated before <paramref name="cutoff"/>, and trims each load so
    /// it no longer claims those dates. One transaction per ticker, under the same lock as a load.
    /// </summary>
    public async Task<int> PurgeOlderThanAsync(DateOnly cutoff, CancellationToken cancellationToken)
    {
        var tickers = await db.BacktestUnderlyingBars.AsNoTracking().Select(b => b.Underlying)
            .Union(db.BacktestOptionBars.AsNoTracking().Select(b => b.Underlying))
            .Union(db.BacktestDividends.AsNoTracking().Select(d => d.Underlying))
            .Union(db.BacktestDataLoads.AsNoTracking().Select(l => l.Underlying))
            .Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        foreach (var ticker in tickers)
        {
            await PurgeTickerAsync(ticker, cutoff, cancellationToken).ConfigureAwait(false);
        }

        return tickers.Count;
    }

    // A coverage row with these settings says the underlying's sessions were asked for, and nothing about options.
    // A backtest's match needs a wider band and a longer expiry, so this row does not answer one. It and the option
    // bars History and the scanner store have no rate (null), so a backtest at any rate, 0 included, never reads them
    // as solved. 
    private const int SessionsOnlyDays = 0;
    private const decimal SessionsOnlyBand = 0m;

    private async Task EnsureUnderlyingAsync(Ticker ticker, DateOnly from, DateOnly through, string feed,
        CancellationToken cancellationToken)
    {
        var loads = await db.BacktestDataLoads.AsNoTracking()
            .Where(l => l.Underlying == ticker.Value && l.Feed == feed)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var gaps = MissingIntervals(from, through, loads.Select(l => (l.FirstDate, l.LastDate)));
        if (gaps.Count == 0)
        {
            return;
        }

        var fetched = new List<(DateOnly First, DateOnly Last, List<BacktestUnderlyingBar> Bars)>();
        foreach (var (first, last) in gaps)
        {
            var stock = LastPerSession(await market.GetDailyBarsAsync(ticker, first, last, cancellationToken).ConfigureAwait(false))
                .Where(b => b.Date >= first && b.Date <= last)
                .Select(b => new BacktestUnderlyingBar
                {
                    Underlying = ticker.Value,
                    Date = b.Date,
                    Open = b.Open,
                    High = b.High,
                    Low = b.Low,
                    Close = b.Close,
                    Freshness = Freshness(b.Provenance.Freshness),
                    Feed = feed,
                })
                .ToList();
            fetched.Add((first, last, stock));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlAsync(
            $"""SELECT pg_advisory_xact_lock(hashtext({ticker.Value}))""", cancellationToken).ConfigureAwait(false);
        var current = await db.BacktestDataLoads.AsNoTracking()
            .Where(l => l.Underlying == ticker.Value && l.Feed == feed)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var still = MissingIntervals(from, through, current.Select(l => (l.FirstDate, l.LastDate)));
        var loadedAt = clock.GetUtcNow().ToUniversalTime();
        foreach (var (first, last) in still)
        {
            var bars = fetched.SelectMany(interval => interval.Bars)
                .Where(b => b.Date >= first && b.Date <= last)
                .ToList();
            if (bars.Count == 0 && HasWeekday(first, last))
            {
                // The provider had no bars for a range with a weekday in it: not yet published, or not there at all.
                // Record no coverage, so the next read asks the provider again; History's day-later retries need it
                // (FR-12). A weekend alone has no session, so it is recorded and never asked for again.
                continue;
            }

            await InsertUnderlyingAsync(bars, cancellationToken).ConfigureAwait(false);
            db.BacktestDataLoads.Add(new BacktestDataLoad
            {
                Underlying = ticker.Value,
                FirstDate = first,
                LastDate = last,
                MaxDaysToExpiry = SessionsOnlyDays,
                StrikeBandPercent = SessionsOnlyBand,
                RiskFreeRate = null,
                Feed = feed,
                LoadedAt = loadedAt,
                Freshness = bars.Select(b => b.Freshness).DefaultIfEmpty(DataFreshness.Simulated).Max(),
                ContractCount = 0,
                OptionBarCount = 0,
                UnknownCount = 0,
            });
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureContractAsync(OptionSymbol contract, Ticker ticker, DateOnly from, DateOnly through,
        string feed, CancellationToken cancellationToken)
    {
        await EnsureUnderlyingAsync(ticker, from, through, feed, cancellationToken).ConfigureAwait(false);
        var right = contract.Right == ProviderRight.Put ? CoreRight.Put : CoreRight.Call;
        var sessions = await db.BacktestUnderlyingBars.AsNoTracking()
            .Where(b => b.Underlying == ticker.Value && b.Feed == feed && b.Date >= from && b.Date <= through)
            .Select(b => new { b.Date, b.Close })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var closeOn = sessions.ToDictionary(b => b.Date, b => b.Close);
        var storedDates = await db.BacktestOptionBars.AsNoTracking()
            .Where(b => b.Underlying == ticker.Value && b.Feed == feed && b.Expiry == contract.Expiry
                && b.Right == right && b.Strike == contract.Strike && b.Date >= from && b.Date <= through)
            .Select(b => b.Date)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var stored = storedDates.Select(date => (contract.Expiry, right, contract.Strike, date)).ToHashSet();
        var ranges = MissingBarRanges(from, through, closeOn, stored, (contract.Expiry, right, contract.Strike));
        if (ranges.Count == 0)
        {
            return;
        }

        var bars = new List<BacktestOptionBar>();
        foreach (var (rangeFirst, rangeLast) in ranges)
        {
            var read = await market.GetOptionBarsAsync(contract, rangeFirst, rangeLast, cancellationToken).ConfigureAwait(false);
            var traded = new HashSet<DateOnly>();
            foreach (var bar in read.Where(b => b.Date >= rangeFirst && b.Date <= rangeLast))
            {
                if (!closeOn.TryGetValue(bar.Date, out var underlyingClose))
                {
                    continue;
                }

                traded.Add(bar.Date);
                bars.Add(new BacktestOptionBar
                {
                    Underlying = ticker.Value,
                    Expiry = contract.Expiry,
                    Right = right,
                    Strike = contract.Strike,
                    Date = bar.Date,
                    Close = bar.Close,
                    Volume = bar.Volume,
                    TradeCount = bar.TradeCount,
                    UnderlyingClose = underlyingClose,
                    RiskFreeRate = null,
                    Freshness = Freshness(bar.Provenance.Freshness),
                    Feed = feed,
                });
            }

            for (var day = rangeFirst; day <= rangeLast; day = day.AddDays(1))
            {
                if (!closeOn.TryGetValue(day, out var underlyingClose) || traded.Contains(day))
                {
                    continue;
                }

                bars.Add(new BacktestOptionBar
                {
                    Underlying = ticker.Value,
                    Expiry = contract.Expiry,
                    Right = right,
                    Strike = contract.Strike,
                    Date = day,
                    UnderlyingClose = underlyingClose,
                    RiskFreeRate = null,
                    Freshness = DataFreshness.Simulated,
                    Feed = feed,
                    NoTrade = true,
                });
            }
        }

        bars = bars.GroupBy(b => (b.Expiry, b.Right, b.Strike, b.Date)).Select(g => g.Last()).ToList();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlAsync(
            $"""SELECT pg_advisory_xact_lock(hashtext({ticker.Value}))""", cancellationToken).ConfigureAwait(false);
        await InsertOptionBarsAsync(bars, cancellationToken, replace: false).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task PurgeTickerAsync(string ticker, DateOnly cutoff, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlAsync(
            $"""SELECT pg_advisory_xact_lock(hashtext({ticker}))""", cancellationToken).ConfigureAwait(false);
        await db.BacktestOptionBars.Where(b => b.Underlying == ticker && b.Date < cutoff)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.BacktestUnderlyingBars.Where(b => b.Underlying == ticker && b.Date < cutoff)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.BacktestDividends.Where(d => d.Underlying == ticker && d.ExDate < cutoff)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        var loads = await db.BacktestDataLoads
            .Where(l => l.Underlying == ticker && l.FirstDate < cutoff)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var load in loads)
        {
            db.BacktestDataLoads.Remove(load);
            if (load.LastDate >= cutoff)
            {
                db.BacktestDataLoads.Add(CopyLoad(load, cutoff));
            }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static BacktestDataLoad CopyLoad(BacktestDataLoad load, DateOnly first) => new()
    {
        Underlying = load.Underlying,
        FirstDate = first,
        LastDate = load.LastDate,
        MaxDaysToExpiry = load.MaxDaysToExpiry,
        StrikeBandPercent = load.StrikeBandPercent,
        RiskFreeRate = load.RiskFreeRate,
        Feed = load.Feed,
        LoadedAt = load.LoadedAt,
        Freshness = load.Freshness,
        ContractCount = load.ContractCount,
        OptionBarCount = load.OptionBarCount,
        UnknownCount = load.UnknownCount,
    };

    private async Task InsertOptionBarsUnlessStoredAsync(List<BacktestOptionBar> bars, CancellationToken cancellationToken)
    {
        if (bars.Count == 0)
        {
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
            ON CONFLICT ("Underlying", "Expiry", "Right", "Strike", "Date", "Feed") DO NOTHING
            """, cancellationToken).ConfigureAwait(false);
    }

    private static bool HasWeekday(DateOnly first, DateOnly last)
    {
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                return true;
            }
        }

        return false;
    }

    private static void CheckFeed(string feed)
    {
        if (string.IsNullOrWhiteSpace(feed) || feed.Length > 32)
        {
            throw new ArgumentException("Validation: the feed is empty or longer than 32 characters.", nameof(feed));
        }
    }

    private static ProviderFreshness ToProvider(DataFreshness freshness) => freshness switch
    {
        DataFreshness.Live => ProviderFreshness.Live,
        DataFreshness.Delayed => ProviderFreshness.Delayed,
        _ => ProviderFreshness.Simulated,
    };
}
