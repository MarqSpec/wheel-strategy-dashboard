using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.History;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Backtest;

// reference: REQUIREMENTS.md FR-12, FR-13;
// A range the provider answered with no bars is not recorded as covered when it has a weekday in it, so the next read
// asks the provider again and History's day-later retries can fill an empty put path. A weekend with no bars is
// recorded, so it is never asked for again.
[Trait("Deployment", "None")]
public sealed class BacktestCacheEmptyReadTests(MigratedDatabaseFixture database) : IClassFixture<MigratedDatabaseFixture>
{
    // Wednesday 2026-07-01, 11:30 in New York.
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 15, 30, 0, TimeSpan.Zero);
    private static readonly BacktestDataSettings Settings = new();

    private static RecordingMarket Market(DateTimeOffset now, bool empty = false)
    {
        var market = new RecordingMarket(new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions()), new FixedClock(now)));
        if (empty)
        {
            market.ReshapeDailyBars = _ => [];
            market.ReshapeOptionBars = _ => [];
        }

        return market;
    }

    private static BacktestDataLoader Loader(WheelDbContext db, IMarketDataProvider market, DateTimeOffset now) =>
        new(db, market, new FixedClock(now), NullLogger<BacktestDataLoader>.Instance);

    private static IEnumerable<string> BarCalls(RecordingMarket market) =>
        market.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal));

    [Fact]
    public async Task ReadDailyBars_ShouldAskTheProviderAgain_WhenItHadNoBarsForAWeekRange()
    {
        await ClearAsync("GLBX");
        var ticker = Ticker.Parse("GLBX");
        var monday = new DateOnly(2026, 6, 1);
        var friday = new DateOnly(2026, 6, 5);

        var empty = Market(Now, empty: true);
        await using (var db = database.NewContext())
        {
            (await Loader(db, empty, Now).ReadDailyBarsAsync(ticker, monday, friday, Settings.Feed, CancellationToken.None))
                .Should().BeEmpty();
        }

        BarCalls(empty).Should().ContainSingle();
        await using (var read = database.NewContext())
        {
            (await read.BacktestDataLoads.AnyAsync(l => l.Underlying == "GLBX")).Should().BeFalse("an empty answer is not coverage");
        }

        var filled = Market(Now);
        await using (var db = database.NewContext())
        {
            (await Loader(db, filled, Now).ReadDailyBarsAsync(ticker, monday, friday, Settings.Feed, CancellationToken.None))
                .Select(b => b.Date).Should().Equal(monday, monday.AddDays(1), monday.AddDays(2), monday.AddDays(3), friday);
        }

        BarCalls(filled).Should().Equal("bars GLBX 2026-06-01 2026-06-05");

        var cached = Market(Now);
        await using (var db = database.NewContext())
        {
            (await Loader(db, cached, Now).ReadDailyBarsAsync(ticker, monday, friday, Settings.Feed, CancellationToken.None))
                .Should().HaveCount(5);
        }

        BarCalls(cached).Should().BeEmpty("the filled range is covered");
    }

    [Fact]
    public async Task ReadDailyBars_ShouldRecordAWeekendWithNoBars_AndNotAskForItAgain()
    {
        await ClearAsync("INIT");
        var ticker = Ticker.Parse("INIT");
        var saturday = new DateOnly(2026, 6, 6);
        var sunday = new DateOnly(2026, 6, 7);

        var first = Market(Now);
        await using (var db = database.NewContext())
        {
            (await Loader(db, first, Now).ReadDailyBarsAsync(ticker, saturday, sunday, Settings.Feed, CancellationToken.None))
                .Should().BeEmpty();
        }

        BarCalls(first).Should().ContainSingle();

        var second = Market(Now);
        await using (var db = database.NewContext())
        {
            await Loader(db, second, Now).ReadDailyBarsAsync(ticker, saturday, sunday, Settings.Feed, CancellationToken.None);
        }

        BarCalls(second).Should().BeEmpty("a weekend has no session to wait for");
    }

    // A read that spans two gaps around stored coverage: the first gap is empty on weekdays and the second has bars.
    // The second is stored and covered, and the first is left for the next read.
    [Fact]
    public async Task ReadDailyBars_ShouldStoreALaterGapWithBars_WhenAnEarlierGapIsEmpty()
    {
        await ClearAsync("UMBR");
        var ticker = Ticker.Parse("UMBR");
        var monday = new DateOnly(2026, 6, 8);
        var wednesday = new DateOnly(2026, 6, 10);
        var friday = new DateOnly(2026, 6, 12);

        await using (var db = database.NewContext())
        {
            await Loader(db, Market(Now), Now).ReadDailyBarsAsync(ticker, wednesday, wednesday, Settings.Feed, CancellationToken.None);
        }

        // Mon and Tue come back empty; Thu and Fri have bars.
        var market = Market(Now);
        market.ReshapeDailyBars = bars => [.. bars.Where(b => b.Date > wednesday)];
        await using (var db = database.NewContext())
        {
            (await Loader(db, market, Now).ReadDailyBarsAsync(ticker, monday, friday, Settings.Feed, CancellationToken.None))
                .Select(b => b.Date).Should().Equal(wednesday, wednesday.AddDays(1), friday);
        }

        BarCalls(market).Should().Equal("bars UMBR 2026-06-08 2026-06-09", "bars UMBR 2026-06-11 2026-06-12");
        await using var read = database.NewContext();
        (await read.BacktestDataLoads.Where(l => l.Underlying == "UMBR").OrderBy(l => l.FirstDate)
                .Select(l => new { l.FirstDate, l.LastDate }).ToListAsync())
            .Should().Equal(new { FirstDate = wednesday, LastDate = wednesday }, new { FirstDate = wednesday.AddDays(1), LastDate = friday });
        (await read.BacktestUnderlyingBars.Where(b => b.Underlying == "UMBR").OrderBy(b => b.Date).Select(b => b.Date).ToListAsync())
            .Should().Equal(wednesday, wednesday.AddDays(1), friday);
    }

    // Holiday-shaped gaps: a lone weekday, and a weekend that runs into a Monday. Both have a weekday in them, so an
    // empty answer is not recorded and the next read asks again (one session's cost, documented in D-21).
    [Theory]
    [InlineData("STRK", "2026-05-25", "2026-05-25")]
    [InlineData("TYRL", "2026-05-23", "2026-05-25")]
    public async Task ReadDailyBars_ShouldNotRecordAnEmptyGap_WhenItsOnlyWeekdayIsItsLastOrOnlyDay(string symbol, string from, string to)
    {
        await ClearAsync(symbol);
        var ticker = Ticker.Parse(symbol);
        var first = DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture);
        var last = DateOnly.Parse(to, System.Globalization.CultureInfo.InvariantCulture);

        await using (var db = database.NewContext())
        {
            await Loader(db, Market(Now, empty: true), Now).ReadDailyBarsAsync(ticker, first, last, Settings.Feed, CancellationToken.None);
        }

        await using (var read = database.NewContext())
        {
            (await read.BacktestDataLoads.AnyAsync(l => l.Underlying == symbol)).Should().BeFalse();
        }

        var again = Market(Now, empty: true);
        await using (var db = database.NewContext())
        {
            await Loader(db, again, Now).ReadDailyBarsAsync(ticker, first, last, Settings.Feed, CancellationToken.None);
        }

        BarCalls(again).Should().ContainSingle("the empty gap is asked for again");
    }

    // FR-12 through the cache: one empty read, then a day later the provider has the bars, and the path fills.
    [Fact]
    public async Task ReadDue_ShouldFillAnEmptyPathADayLater_WhenItReadsThroughTheCache()
    {
        var quoted = new DateTimeOffset(2026, 4, 1, 15, 0, 0, TimeSpan.Zero);
        var expiry = new DateOnly(2026, 5, 15);
        await ClearAsync("ACME");
        var bars = await Market(Now).GetDailyBarsAsync(Ticker.Parse("ACME"), new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 1), CancellationToken.None);
        var strike = Math.Round(bars.Single().Close * 0.95m, 0);
        await using (var db = database.NewContext())
        {
            var run = Seed.ScanRun(Seed.RuleSet(), quoted);
            run.Candidates.Add(new ScanCandidate
            {
                Underlying = "ACME",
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

        async Task PassAsync(RecordingMarket market, DateTimeOffset now)
        {
            await using var db = database.NewContext();
            await new PutPathReader(db, market, new FixedClock(now), NullLogger<PutPathReader>.Instance, Loader(db, market, now), Settings)
                .ReadDueAsync(10, CancellationToken.None);
        }

        await PassAsync(Market(Now, empty: true), Now);
        await using (var read = database.NewContext())
        {
            var empty = await read.PutPaths.SingleAsync(p => p.Underlying == "ACME");
            empty.Reads.Should().Be(1);
            empty.DayCount.Should().Be(0);
        }

        var later = Now.AddDays(1);
        var market = Market(later);
        await PassAsync(market, later);

        BarCalls(market).Should().NotBeEmpty("the retry reaches the provider");
        await using var check = database.NewContext();
        var path = await check.PutPaths.SingleAsync(p => p.Underlying == "ACME");
        path.Reads.Should().Be(2);
        path.DayCount.Should().BePositive().And.Be(HistoryService.Days(path.DaysJson).Count);
        HistoryService.Days(path.DaysJson).Should().Contain(d => d.OptionClose != null, "the put's own bars are read too");
    }

    private async Task ClearAsync(string ticker)
    {
        await using var db = database.NewContext();
        await db.BacktestOptionBars.Where(b => b.Underlying == ticker).ExecuteDeleteAsync();
        await db.BacktestUnderlyingBars.Where(b => b.Underlying == ticker).ExecuteDeleteAsync();
        await db.BacktestDividends.Where(d => d.Underlying == ticker).ExecuteDeleteAsync();
        await db.BacktestDataLoads.Where(l => l.Underlying == ticker).ExecuteDeleteAsync();
        await db.PutPaths.Where(p => p.Underlying == ticker).ExecuteDeleteAsync();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
