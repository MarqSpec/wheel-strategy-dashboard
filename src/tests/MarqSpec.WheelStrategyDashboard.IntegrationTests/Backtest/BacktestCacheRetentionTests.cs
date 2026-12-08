using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.History;
using MarqSpec.WheelStrategyDashboard.Core.Scanning;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Backtest;

// reference: REQUIREMENTS.md FR-12, FR-13.1, FR-13.2, D-21;
// The purge keeps the session dated on its cutoff and drops the day before it, and History and the
// scanner read a cached range from the cache. Live quotes stay on the provider.
[Trait("Deployment", "None")]
public sealed class BacktestCacheRetentionTests(MigratedDatabaseFixture database) : IClassFixture<MigratedDatabaseFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 15, 30, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 7, 1);
    // The default window's cutoff: exactly three years before today, which is kept, and the day before it.
    private static readonly DateOnly Kept = new(2023, 7, 1);
    private static readonly DateOnly Purged = new(2023, 6, 30);
    private static readonly BacktestDataSettings Settings = new();

    private static RecordingMarket Market() =>
        new(new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions()), new FixedClock(Now)));

    private static BacktestDataLoader Loader(WheelDbContext db, IMarketDataProvider market) =>
        new(db, market, new FixedClock(Now), NullLogger<BacktestDataLoader>.Instance);

    [Fact]
    public async Task PurgeOlderThan_ShouldDropTheDayBeforeTheCutoff_AndKeepTheCutoff()
    {
        await ClearAsync("ZZZZ");
        await using (var db = database.NewContext())
        {
            db.BacktestUnderlyingBars.AddRange(Bar(Purged), Bar(Kept));
            db.BacktestOptionBars.AddRange(Option(Purged), Option(Kept));
            db.BacktestDividends.AddRange(Dividend(Purged), Dividend(Kept));
            db.BacktestDataLoads.Add(Load(Purged, Kept.AddDays(30)));
            await db.SaveChangesAsync();
        }

        var cutoff = new BacktestDataOptions().RetentionCutoff(Today);
        cutoff.Should().Be(Kept);
        await using (var db = database.NewContext())
        {
            await Loader(db, Market()).PurgeOlderThanAsync(cutoff, CancellationToken.None);
        }

        await using var read = database.NewContext();
        (await read.BacktestUnderlyingBars.Where(b => b.Underlying == "ZZZZ").Select(b => b.Date).ToListAsync())
            .Should().Equal(Kept);
        (await read.BacktestOptionBars.Where(b => b.Underlying == "ZZZZ").Select(b => b.Date).ToListAsync())
            .Should().Equal(Kept);
        (await read.BacktestDividends.Where(d => d.Underlying == "ZZZZ").Select(d => d.ExDate).ToListAsync())
            .Should().Equal(Kept);
        var load = await read.BacktestDataLoads.SingleAsync(l => l.Underlying == "ZZZZ");
        load.FirstDate.Should().Be(Kept);
        load.LastDate.Should().Be(Kept.AddDays(30));
    }

    [Fact]
    public async Task ReadDailyBars_ShouldFetchOnlyThePurgedGap_WhenCoverageWasTrimmed()
    {
        await ClearAsync("ZZZZ");
        await using (var db = database.NewContext())
        {
            db.BacktestUnderlyingBars.Add(Bar(Kept));
            db.BacktestDataLoads.Add(Load(Purged, Kept.AddDays(30)));
            await db.SaveChangesAsync();
            await Loader(db, Market()).PurgeOlderThanAsync(Kept, CancellationToken.None);
        }

        var market = Market();
        await using var read = database.NewContext();
        await Loader(read, market).ReadDailyBarsAsync(Ticker.Parse("ZZZZ"), Purged, Kept.AddDays(30), Settings.Feed, CancellationToken.None);

        market.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal))
            .Should().Equal("bars ZZZZ 2023-06-30 2023-06-30");
    }

    // A load holds the ticker's advisory lock while it writes bars and coverage. The purge takes the same lock, so it
    // waits for a load in flight instead of deleting and trimming under it.
    [Fact]
    public async Task PurgeOlderThan_ShouldWaitForTheTickersLock_WhenALoadHoldsIt()
    {
        await ClearAsync("ZZZZ");
        await using (var db = database.NewContext())
        {
            db.BacktestUnderlyingBars.Add(Bar(Purged));
            db.BacktestDataLoads.Add(Load(Purged, Kept));
            await db.SaveChangesAsync();
        }

        await using var holder = database.NewContext();
        await using var held = await holder.Database.BeginTransactionAsync();
        await holder.Database.ExecuteSqlAsync($"""SELECT pg_advisory_xact_lock(hashtext({"ZZZZ"}))""");

        await using var purging = database.NewContext();
        var purge = Loader(purging, Market()).PurgeOlderThanAsync(Kept, CancellationToken.None);
        var first = await Task.WhenAny(purge, Task.Delay(TimeSpan.FromSeconds(1)));

        first.Should().NotBeSameAs(purge, "the purge waits for the lock the load holds");
        await using (var read = database.NewContext())
        {
            (await read.BacktestUnderlyingBars.AnyAsync(b => b.Underlying == "ZZZZ" && b.Date == Purged)).Should().BeTrue();
            (await read.BacktestDataLoads.SingleAsync(l => l.Underlying == "ZZZZ")).FirstDate.Should().Be(Purged);
        }

        await held.CommitAsync();
        await purge.WaitAsync(TimeSpan.FromSeconds(30));

        await using (var read = database.NewContext())
        {
            (await read.BacktestUnderlyingBars.AnyAsync(b => b.Underlying == "ZZZZ")).Should().BeFalse();
            var load = await read.BacktestDataLoads.SingleAsync(l => l.Underlying == "ZZZZ");
            load.FirstDate.Should().Be(Kept);
            load.LastDate.Should().Be(Kept);
        }
    }

    // History and the scanner store a contract's bars with no rate and no IV. A backtest at a 0% rate, which the
    // options allow, must solve those bars itself and read what a straight load at that rate reads.
    [Fact]
    public async Task LoadAsync_ShouldSolveTheBarsHistoryStored_WhenTheRateIsZero()
    {
        var settings = new BacktestDataSettings(RiskFreeRate: 0m, StrikeBandPercent: 10m);
        var from = new DateOnly(2026, 3, 2);
        var to = new DateOnly(2026, 3, 13);
        await ClearAsync("STRK");
        BacktestHistory straight;
        await using (var db = database.NewContext())
        {
            var loader = Loader(db, Market());
            await loader.LoadAsync(["STRK"], from, to, 30, settings, CancellationToken.None);
            straight = await loader.ReadAsync("STRK", from, to, 30, settings, CancellationToken.None);
        }

        straight.OptionBars.Should().Contain(b => b.ImpliedVolatility != null);
        await ClearAsync("STRK");
        var contracts = straight.OptionBars.Select(b => (b.Expiry, b.Right, b.Strike)).Distinct().ToList();
        await using (var db = database.NewContext())
        {
            var loader = Loader(db, Market());
            foreach (var (expiry, right, strike) in contracts)
            {
                var symbol = OptionSymbol.Create(Ticker.Parse("STRK"), expiry,
                    right == Core.Wheel.OptionRight.Put ? OptionRight.Put : OptionRight.Call, strike);
                await loader.ReadOptionBarsAsync(symbol, from, to, settings.Feed, CancellationToken.None);
            }
        }

        await using (var db = database.NewContext())
        {
            (await db.BacktestOptionBars.Where(b => b.Underlying == "STRK" && !b.NoTrade).ToListAsync())
                .Should().NotBeEmpty().And.OnlyContain(b => b.ImpliedVolatility == null && b.Delta == null);
        }

        BacktestHistory after;
        await using (var db = database.NewContext())
        {
            var loader = Loader(db, Market());
            await loader.LoadAsync(["STRK"], from, to, 30, settings, CancellationToken.None);
            after = await loader.ReadAsync("STRK", from, to, 30, settings, CancellationToken.None);
        }

        after.OptionBars.Select(b => (b.Expiry, b.Right, b.Strike, b.Date, b.ImpliedVolatility, b.Delta))
            .Should().Equal(straight.OptionBars.Select(b => (b.Expiry, b.Right, b.Strike, b.Date, b.ImpliedVolatility, b.Delta)));
    }

    // The sessions-only coverage History writes has no rate, so a backtest at another rate does not cut it back, and
    // History reads those sessions again from the cache.
    [Fact]
    public async Task LoadAsync_ShouldLeaveTheSessionsOnlyCoverage_WhenABacktestLoadsTheSameDates()
    {
        var from = new DateOnly(2026, 3, 2);
        var to = new DateOnly(2026, 3, 13);
        await ClearAsync("WAYN");
        await using (var db = database.NewContext())
        {
            await Loader(db, Market()).ReadDailyBarsAsync(Ticker.Parse("WAYN"), from, to, Settings.Feed, CancellationToken.None);
        }

        await using (var db = database.NewContext())
        {
            await Loader(db, Market()).LoadAsync(["WAYN"], from, to, 30, Settings, CancellationToken.None);
        }

        await using (var db = database.NewContext())
        {
            var sessionsOnly = await db.BacktestDataLoads.Where(l => l.Underlying == "WAYN" && l.MaxDaysToExpiry == 0).ToListAsync();
            sessionsOnly.Should().ContainSingle().Which.Should().Match<BacktestDataLoad>(
                l => l.FirstDate == from && l.LastDate == to && l.RiskFreeRate == null);
        }

        var market = Market();
        await using var read = database.NewContext();
        await Loader(read, market).ReadDailyBarsAsync(Ticker.Parse("WAYN"), from, to, Settings.Feed, CancellationToken.None);
        market.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ReadDue_ShouldNotCallTheProvider_WhenThePathWasCached()
    {
        var quoted = new DateTimeOffset(2026, 4, 1, 15, 0, 0, TimeSpan.Zero);
        var expiry = new DateOnly(2026, 5, 15);
        await ClearAsync("WHLX");
        var bars = await Market().GetDailyBarsAsync(Ticker.Parse("WHLX"), new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 1), CancellationToken.None);
        var strike = Math.Round(bars.Single().Close * 0.95m, 0);
        await using (var db = database.NewContext())
        {
            var run = Seed.ScanRun(Seed.RuleSet(), quoted);
            run.Candidates.Add(new ScanCandidate
            {
                Underlying = "WHLX",
                UnderlyingPrice = strike / 0.95m,
                Strike = strike,
                Expiry = expiry,
                Dte = 44,
                Delta = -0.22m,
                PremiumPerShare = 1m,
                SpreadPercent = 5m,
                OpenInterest = 800,
                Collateral = strike * 100m,
                ProjectedAnnualizedReturn = 0.20m,
                Freshness = DataFreshness.Simulated,
                QuotedAt = quoted,
            });
            db.Add(run);
            await db.SaveChangesAsync();
        }

        var firstMarket = Market();
        await using (var db = database.NewContext())
        {
            await new PutPathReader(db, firstMarket, new FixedClock(Now), NullLogger<PutPathReader>.Instance, Loader(db, firstMarket), Settings)
                .ReadDueAsync(10, CancellationToken.None);
        }

        firstMarket.Calls.Should().Contain(c => c.StartsWith("bars ", StringComparison.Ordinal));
        await using (var db = database.NewContext())
        {
            await db.PutPaths.Where(p => p.Underlying == "WHLX").ExecuteDeleteAsync();
        }

        var second = Market();
        await using (var db = database.NewContext())
        {
            await new PutPathReader(db, second, new FixedClock(Now), NullLogger<PutPathReader>.Instance, Loader(db, second), Settings)
                .ReadDueAsync(10, CancellationToken.None);
        }

        second.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal) || c.StartsWith("option ", StringComparison.Ordinal))
            .Should().BeEmpty();
        await using var read = database.NewContext();
        (await read.PutPaths.SingleAsync(p => p.Underlying == "WHLX")).DayCount.Should().BePositive();
    }

    [Fact]
    public async Task Run_ShouldReadCachedClosesWithoutTheProvider_AndStillQuoteLive()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 1, 15, 30, 0, TimeSpan.Zero));
        var today = new DateOnly(2026, 12, 1);
        var filter = new ScanFilter { Version = ScanFilter.CurrentVersion, Cash = 1_000_000m };
        var first = new CallLog(new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions()), clock));
        await ScanAsync(filter, first, clock);

        var second = new CallLog(new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions()), clock));
        await ScanAsync(filter, second, clock);

        second.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal))
            .Should().NotBeEmpty().And.OnlyContain(c => c.EndsWith($"{today:yyyy-MM-dd} {today:yyyy-MM-dd}", StringComparison.Ordinal));
        second.Calls.Where(c => c.StartsWith("option ", StringComparison.Ordinal))
            .Should().NotBeEmpty().And.OnlyContain(c => c.EndsWith($"{today:yyyy-MM-dd} {today:yyyy-MM-dd}", StringComparison.Ordinal));
        second.Calls.Should().Contain(c => c.StartsWith("quote ", StringComparison.Ordinal));
        second.Calls.Should().Contain(c => c.StartsWith("chain ", StringComparison.Ordinal));
    }

    private async Task ScanAsync(ScanFilter filter, CallLog market, TimeProvider clock)
    {
        long runId;
        await using (var db = database.NewContext())
        {
            var service = Service(db, market, clock);
            runId = (await service.StartAsync(filter, ScanTrigger.OnDemand, CancellationToken.None)).Id;
        }

        await using (var db = database.NewContext())
        {
            await Service(db, market, clock).RunAsync(runId, CancellationToken.None);
        }
    }

    private static ScanService Service(WheelDbContext db, CallLog market, TimeProvider clock) =>
        new(db, market, clock, NullLogger<ScanService>.Instance, ScanOptions.Default with
        {
            RateLimitBackoff = TimeSpan.Zero,
            MaxBackoff = TimeSpan.Zero,
        }, new BacktestDataLoader(db, market, clock, NullLogger<BacktestDataLoader>.Instance), Settings);

    private async Task ClearAsync(string ticker)
    {
        await using var db = database.NewContext();
        await db.BacktestOptionBars.Where(b => b.Underlying == ticker).ExecuteDeleteAsync();
        await db.BacktestUnderlyingBars.Where(b => b.Underlying == ticker).ExecuteDeleteAsync();
        await db.BacktestDividends.Where(d => d.Underlying == ticker).ExecuteDeleteAsync();
        await db.BacktestDataLoads.Where(l => l.Underlying == ticker).ExecuteDeleteAsync();
        await db.PutPaths.Where(p => p.Underlying == ticker).ExecuteDeleteAsync();
    }

    private static BacktestUnderlyingBar Bar(DateOnly date) => new()
    {
        Underlying = "ZZZZ",
        Date = date,
        Open = 1,
        High = 1,
        Low = 1,
        Close = 1,
        Freshness = DataFreshness.Simulated,
        Feed = Settings.Feed,
    };

    private static BacktestOptionBar Option(DateOnly date) => new()
    {
        Underlying = "ZZZZ",
        Expiry = date.AddDays(7),
        Right = Core.Wheel.OptionRight.Put,
        Strike = 10,
        Date = date,
        Close = 1,
        Volume = 1,
        TradeCount = 1,
        UnderlyingClose = 1,
        RiskFreeRate = Settings.RiskFreeRate,
        Freshness = DataFreshness.Simulated,
        Feed = Settings.Feed,
    };

    private static BacktestDividend Dividend(DateOnly exDate) => new()
    {
        Underlying = "ZZZZ",
        ExDate = exDate,
        Cash = 0.25m,
        Feed = Settings.Feed,
    };

    private static BacktestDataLoad Load(DateOnly first, DateOnly last) => new()
    {
        Underlying = "ZZZZ",
        FirstDate = first,
        LastDate = last,
        MaxDaysToExpiry = 30,
        StrikeBandPercent = 30,
        RiskFreeRate = Settings.RiskFreeRate,
        Feed = Settings.Feed,
        LoadedAt = Now,
        Freshness = DataFreshness.Simulated,
    };

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class CallLog(IMarketDataProvider inner) : IMarketDataProvider
    {
        public List<string> Calls { get; } = [];

        public Task<IReadOnlyList<OptionableAsset>> GetOptionableAssetsAsync(CancellationToken cancellationToken) =>
            inner.GetOptionableAssetsAsync(cancellationToken);

        public Task<StockQuote> GetLatestStockQuoteAsync(Ticker ticker, CancellationToken cancellationToken)
        {
            Calls.Add($"quote {ticker}");
            return inner.GetLatestStockQuoteAsync(ticker, cancellationToken);
        }

        public Task<IReadOnlyList<DailyBar>> GetDailyBarsAsync(Ticker ticker, DateOnly firstDate, DateOnly lastDate,
            CancellationToken cancellationToken)
        {
            Calls.Add($"bars {ticker} {firstDate:yyyy-MM-dd} {lastDate:yyyy-MM-dd}");
            return inner.GetDailyBarsAsync(ticker, firstDate, lastDate, cancellationToken);
        }

        public Task<IReadOnlyList<OptionChainEntry>> GetOptionChainAsync(Ticker underlying, DateOnly expiry,
            CancellationToken cancellationToken)
        {
            Calls.Add($"chain {underlying} {expiry:yyyy-MM-dd}");
            return inner.GetOptionChainAsync(underlying, expiry, cancellationToken);
        }

        public Task<IReadOnlyList<OptionContract>> GetOptionContractsAsync(Ticker underlying, DateOnly firstExpiry,
            DateOnly lastExpiry, CancellationToken cancellationToken) =>
            inner.GetOptionContractsAsync(underlying, firstExpiry, lastExpiry, cancellationToken);

        public Task<IReadOnlyList<OptionBar>> GetOptionBarsAsync(OptionSymbol contract, DateOnly firstDate, DateOnly lastDate,
            CancellationToken cancellationToken)
        {
            Calls.Add($"option {contract} {firstDate:yyyy-MM-dd} {lastDate:yyyy-MM-dd}");
            return inner.GetOptionBarsAsync(contract, firstDate, lastDate, cancellationToken);
        }

        public Task<IReadOnlyList<MarketSession>> GetMarketCalendarAsync(DateOnly firstDate, DateOnly lastDate,
            CancellationToken cancellationToken) => inner.GetMarketCalendarAsync(firstDate, lastDate, cancellationToken);

        public Task<CorporateActions> GetCorporateActionsAsync(Ticker ticker, DateOnly firstDate, DateOnly lastDate,
            CancellationToken cancellationToken) =>
            inner.GetCorporateActionsAsync(ticker, firstDate, lastDate, cancellationToken);
    }
}
