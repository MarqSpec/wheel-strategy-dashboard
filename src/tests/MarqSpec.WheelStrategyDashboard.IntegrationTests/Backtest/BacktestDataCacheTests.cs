using System.Globalization;
using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Backtest;

// reference: REQUIREMENTS.md FR-13.1, FR-13.3, D-10;
// What a request reads is fixed by the request alone, whatever was loaded before it: each test loads a ticker one way,
// clears it, loads it straight, and compares. Today's session is never cached, and a dividend is kept only once it has
// gone ex. The class has a database of its own, so it can clear a ticker without reaching another class's rows.
[Trait("Deployment", "None")]
public sealed class BacktestDataCacheTests(MigratedDatabaseFixture database) : IClassFixture<MigratedDatabaseFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 15, 30, 0, TimeSpan.Zero); // a Wednesday, 11:30 in New York
    private static readonly DateOnly From = new(2026, 3, 2);
    private static readonly DateOnly To = new(2026, 3, 13);
    private static readonly BacktestDataSettings Narrow = new(StrikeBandPercent: 10m);
    private static readonly BacktestDataSettings Wide = new(StrikeBandPercent: 30m);

    private static RecordingMarket Market(DateTimeOffset? now = null) =>
        new(new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions()), new FixedClock(now ?? Now)));

    private static BacktestDataLoader Loader(WheelDbContext db, IMarketDataProvider market, DateTimeOffset? now = null) =>
        new(db, market, new FixedClock(now ?? Now), NullLogger<BacktestDataLoader>.Instance);

    private async Task<(BacktestData Data, BacktestHistory History)> LoadAsync(string ticker, DateOnly from, DateOnly to,
        BacktestDataSettings settings, int maxDaysToExpiry = 30, RecordingMarket? market = null, DateTimeOffset? now = null)
    {
        await using var db = database.NewContext();
        var loader = Loader(db, market ?? Market(now), now);
        var data = await loader.LoadAsync([ticker], from, to, maxDaysToExpiry, settings, CancellationToken.None);
        return (data, await loader.ReadAsync(ticker, from, to, maxDaysToExpiry, settings, CancellationToken.None));
    }

    private async Task ClearAsync(string ticker)
    {
        await using var db = database.NewContext();
        await db.BacktestOptionBars.Where(b => b.Underlying == ticker).ExecuteDeleteAsync();
        await db.BacktestUnderlyingBars.Where(b => b.Underlying == ticker).ExecuteDeleteAsync();
        await db.BacktestDividends.Where(d => d.Underlying == ticker).ExecuteDeleteAsync();
        await db.BacktestDataLoads.Where(l => l.Underlying == ticker).ExecuteDeleteAsync();
    }

    // The history as values: what a run would see, without the cache's keys.
    private static object Values(BacktestHistory history) => new
    {
        history.Ticker,
        Sessions = history.Sessions.Select(b => (b.Date, b.Close)).ToList(),
        Bars = history.OptionBars.Select(b => (b.Date, b.Expiry, b.Right, b.Strike, b.Close, b.RiskFreeRate, b.ImpliedVolatility, b.Delta)).ToList(),
        Dividends = history.Dividends.Select(d => (d.ExDate, d.Cash)).ToList(),
        history.Freshness,
    };

    private async Task AssertSameAsAStraightLoadAsync(string ticker, (BacktestData Data, BacktestHistory History) loaded,
        DateOnly from, DateOnly to, BacktestDataSettings settings, int maxDaysToExpiry = 30)
    {
        await ClearAsync(ticker);
        var straight = await LoadAsync(ticker, from, to, settings, maxDaysToExpiry);

        loaded.History.OptionBars.Should().NotBeEmpty();
        Values(loaded.History).Should().BeEquivalentTo(Values(straight.History), o => o.WithStrictOrdering());
        loaded.Data.Tickers.Single().Should().Be(straight.Data.Tickers.Single() with { FromCache = loaded.Data.Tickers.Single().FromCache });
    }

    private async Task AssertUnionMatchesStraightLoadAsync(string ticker, DateOnly from, DateOnly to, BacktestDataSettings settings,
        int maxDaysToExpiry = 30)
    {
        BacktestHistory loaded;
        await using (var db = database.NewContext())
        {
            loaded = await Loader(db, Market()).ReadAsync(ticker, from, to, maxDaysToExpiry, settings, CancellationToken.None);
        }

        await ClearAsync(ticker);
        var straight = await LoadAsync(ticker, from, to, settings, maxDaysToExpiry);
        loaded.OptionBars.Should().NotBeEmpty();
        Values(loaded).Should().BeEquivalentTo(Values(straight.History), o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task LoadAsync_ShouldReadOnlyBarsAtTheNewRate_AndCountWhatAStraightLoadWould_WhenTheRateAndTheBandChange()
    {
        await LoadAsync("GLBX", From, To, Wide);

        var loaded = await LoadAsync("GLBX", From, To, Narrow with { RiskFreeRate = 0.08m });

        loaded.History.OptionBars.Should().OnlyContain(b => b.RiskFreeRate == 0.08m);
        await using (var db = database.NewContext())
        {
            (await db.BacktestOptionBars.AnyAsync(b => b.Underlying == "GLBX" && b.RiskFreeRate == 0.04m)).Should()
                .BeTrue("the wide band's bars outside the narrow one are still cached at the old rate, and read by nothing");
        }

        await AssertSameAsAStraightLoadAsync("GLBX", loaded, From, To, Narrow with { RiskFreeRate = 0.08m });
    }

    [Fact]
    public async Task ReadAsync_ShouldReadNoBarSolvedAtTheOldRate_WhenAReloadAtANewRateDoesNotReturnEveryBar()
    {
        await LoadAsync("ACME", From, To, Narrow);
        var market = Market();
        market.ReshapeOptionBars = bars => [.. bars.Where((_, i) => i % 2 == 0)];

        var loaded = await LoadAsync("ACME", From, To, Narrow with { RiskFreeRate = 0.08m }, market: market);

        await using var db = database.NewContext();
        var stale = await db.BacktestOptionBars.CountAsync(b => b.Underlying == "ACME" && b.RiskFreeRate == 0.04m);
        stale.Should().BePositive("the bars the reload did not return keep the rate they were solved at");
        loaded.History.OptionBars.Should().NotBeEmpty().And.OnlyContain(b => b.RiskFreeRate == 0.08m);
        loaded.Data.Tickers.Single().OptionBars.Should().Be(loaded.History.OptionBars.Count);
    }

    // A load at another rate re-solves the bars it overlaps, so the load at the first rate no longer describes them and
    // is dropped: going back to the first rate loads again rather than reading a cache that holds the other rate's bars.
    [Fact]
    public async Task LoadAsync_ShouldLoadAgain_AndReadWhatAStraightLoadWould_WhenTheRateGoesBackAfterALoadAtAnother()
    {
        // The first load is wider, so the one at 8% does not cover it: only its other rate makes it superseded, and a
        // load left behind would answer the last request from bars the 8% load rewrote.
        await ClearAsync("WAYN");
        await LoadAsync("WAYN", From, To, Wide);
        await LoadAsync("WAYN", From, To, Narrow with { RiskFreeRate = 0.08m });
        var market = Market();

        var loaded = await LoadAsync("WAYN", From, To, Narrow, market: market);

        market.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal)).Should().Equal("bars WAYN 2026-03-02 2026-03-13");
        loaded.Data.Tickers.Single().FromCache.Should().BeFalse();
        loaded.History.OptionBars.Should().OnlyContain(b => b.RiskFreeRate == 0.04m);
        await AssertSameAsAStraightLoadAsync("WAYN", loaded, From, To, Narrow);
    }

    [Fact]
    public async Task LoadAsync_ShouldCountOnlyTheRequestsBand_WhenAWiderLoadAnswersItFromTheCache()
    {
        await LoadAsync("INIT", From, To, Wide, maxDaysToExpiry: 45);
        var market = Market();

        var loaded = await LoadAsync("INIT", From, To, Narrow, market: market);

        market.Calls.Should().BeEmpty();
        loaded.Data.Tickers.Single().FromCache.Should().BeTrue();
        await AssertSameAsAStraightLoadAsync("INIT", loaded, From, To, Narrow);
    }

    [Fact]
    public async Task LoadAsync_ShouldLoadOnlyTheLaterSessions_AndReadWhatAStraightLoadWould_WhenTheRangeRunsOnPastTheCache()
    {
        var through = new DateOnly(2026, 3, 27);
        await LoadAsync("STRK", From, new DateOnly(2026, 3, 6), Narrow);
        var market = Market();

        var loaded = await LoadAsync("STRK", From, through, Narrow, market: market);

        market.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal)).Should().Equal("bars STRK 2026-03-07 2026-03-27");
        await AssertSameAsAStraightLoadAsync("STRK", loaded, From, through, Narrow);
    }

    [Fact]
    public async Task LoadAsync_ShouldLoadOnlyTheEarlierGap_AndReadWhatAStraightLoadWould_WhenTheCacheBeginsInsideIt()
    {
        await LoadAsync("TYRL", new DateOnly(2026, 3, 9), To, Narrow);
        var market = Market();

        var loaded = await LoadAsync("TYRL", From, To, Narrow, market: market);

        market.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal)).Should().Equal("bars TYRL 2026-03-02 2026-03-08");
        OptionRanges(market).Where(range => range.First >= new DateOnly(2026, 3, 9))
            .Should().OnlyContain(range => range.Last <= new DateOnly(2026, 3, 10));
        await using (var db = database.NewContext())
        {
            (await db.BacktestDataLoads.Where(l => l.Underlying == "TYRL").Select(l => new { l.FirstDate, l.LastDate }).ToListAsync())
                .Should().ContainSingle().Which.Should().Be(new { FirstDate = From, LastDate = To }, "the earlier gap is merged into the load");
        }

        await AssertSameAsAStraightLoadAsync("TYRL", loaded, From, To, Narrow);
    }

    [Fact]
    public async Task LoadAsync_ShouldLoadOnlyTheHole_WhenTwoLoadsLeaveADisjointGap()
    {
        await ClearAsync("WHLX");
        await LoadAsync("WHLX", From, new DateOnly(2026, 3, 6), Narrow);
        await LoadAsync("WHLX", new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 20), Narrow);
        var market = Market();

        var loaded = await LoadAsync("WHLX", new DateOnly(2026, 3, 7), new DateOnly(2026, 3, 15), Narrow, market: market);

        market.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal)).Should().Equal("bars WHLX 2026-03-07 2026-03-15");
        loaded.Data.Tickers.Single().FromCache.Should().BeFalse();
        await using (var db = database.NewContext())
        {
            (await db.BacktestDataLoads.Where(l => l.Underlying == "WHLX").Select(l => new { l.FirstDate, l.LastDate }).ToListAsync())
                .Should().ContainSingle().Which.Should().Be(new { FirstDate = From, LastDate = new DateOnly(2026, 3, 20) });
        }
    }

    [Fact]
    public async Task LoadAsync_ShouldLoadOnlyTheGaps_WhenTheRequestSpansTwoDisjointLoads()
    {
        await ClearAsync("WHLX");
        await LoadAsync("WHLX", new DateOnly(2026, 3, 9), new DateOnly(2026, 3, 11), Narrow);
        await LoadAsync("WHLX", new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 18), Narrow);
        var market = Market();

        var loaded = await LoadAsync("WHLX", From, new DateOnly(2026, 3, 20), Narrow, market: market);

        market.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal)).Should().Equal(
            "bars WHLX 2026-03-02 2026-03-08",
            "bars WHLX 2026-03-12 2026-03-15",
            "bars WHLX 2026-03-19 2026-03-20");
        await using (var db = database.NewContext())
        {
            (await db.BacktestDataLoads.Where(l => l.Underlying == "WHLX").Select(l => new { l.FirstDate, l.LastDate }).ToListAsync())
                .Should().ContainSingle().Which.Should().Be(new { FirstDate = From, LastDate = new DateOnly(2026, 3, 20) });
        }

        await AssertSameAsAStraightLoadAsync("WHLX", loaded, From, new DateOnly(2026, 3, 20), Narrow);
    }

    [Fact]
    public async Task LoadAsync_ShouldRecordCoverage_WhenTheMissingIntervalHasNoSessions()
    {
        await ClearAsync("WHLX");
        var weekend = new DateOnly(2026, 3, 7);
        var market = Market();

        var first = await LoadAsync("WHLX", weekend, weekend.AddDays(1), Narrow, market: market);

        market.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal)).Should().Equal("bars WHLX 2026-03-07 2026-03-08");
        first.History.Sessions.Should().BeEmpty();
        await using (var db = database.NewContext())
        {
            (await db.BacktestUnderlyingBars.AnyAsync(b => b.Underlying == "WHLX")).Should().BeFalse();
            (await db.BacktestDataLoads.SingleAsync(l => l.Underlying == "WHLX")).LastDate.Should().Be(weekend.AddDays(1));
        }

        var again = Market();
        var second = await LoadAsync("WHLX", weekend, weekend.AddDays(1), Narrow, market: again);

        again.Calls.Should().BeEmpty();
        second.Data.Tickers.Single().FromCache.Should().BeTrue();
    }

    // Two loads of the same range at once: the second waits while the first holds the ticker, then reads the range
    // the first stored, so the provider is asked once and one coverage row is written.
    [Fact]
    public async Task LoadAsync_ShouldWaitForTheFirst_AndReadItsRangeFromTheCache_WhenTwoLoadsOfTheSameRangeRunTogether()
    {
        await ClearAsync("WHLX");
        var firstMarket = Market();
        var secondMarket = Market();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        firstMarket.BeforeDailyBars = cancellationToken =>
        {
            reached.TrySetResult();
            return release.Task.WaitAsync(cancellationToken);
        };

        var first = LoadAsync("WHLX", From, To, Narrow, market: firstMarket);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var second = LoadAsync("WHLX", From, To, Narrow, market: secondMarket);
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        second.IsCompleted.Should().BeFalse("the second load waits while the first holds the ticker");
        release.TrySetResult();

        var act = async () => await Task.WhenAll(first, second);
        await act.Should().NotThrowAsync();
        firstMarket.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal)).Should().Equal("bars WHLX 2026-03-02 2026-03-13");
        secondMarket.Calls.Should().BeEmpty("the first load stored the range before the second read the cache");
        (await second).Data.Tickers.Single().FromCache.Should().BeTrue();
        Values((await second).History).Should().BeEquivalentTo(Values((await first).History), o => o.WithStrictOrdering());
        await using var db = database.NewContext();
        var dates = await db.BacktestUnderlyingBars.Where(b => b.Underlying == "WHLX").Select(b => b.Date).ToListAsync();
        dates.Should().OnlyHaveUniqueItems();
        (await db.BacktestDataLoads.CountAsync(l => l.Underlying == "WHLX")).Should().Be(1);
    }

    [Fact]
    public async Task LoadAsync_ShouldLoadTheRangeAgain_WhenTheFeedChanges()
    {
        await ClearAsync("WHLX");
        await LoadAsync("WHLX", From, To, Narrow);
        var market = Market();
        var otherFeed = Narrow with { Feed = "sip/opra" };

        var loaded = await LoadAsync("WHLX", From, To, otherFeed, market: market);

        market.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal)).Should().Equal("bars WHLX 2026-03-02 2026-03-13");
        loaded.Data.Tickers.Single().FromCache.Should().BeFalse();
        var again = Market();
        var cached = await LoadAsync("WHLX", From, To, otherFeed, market: again);
        again.Calls.Should().BeEmpty();
        cached.Data.Tickers.Single().FromCache.Should().BeTrue();
        await using var db = database.NewContext();
        (await db.BacktestUnderlyingBars.Where(b => b.Underlying == "WHLX").Select(b => b.Feed).Distinct().ToListAsync())
            .Should().BeEquivalentTo(BacktestFeeds.Synthetic, "sip/opra");
        var reader = Loader(db, Market());
        var ours = await reader.ReadAsync("WHLX", From, To, 30, Narrow, CancellationToken.None);
        ours.Sessions.Should().NotBeEmpty().And.OnlyContain(b => b.Feed == Narrow.Feed);
        ours.OptionBars.Should().NotBeEmpty().And.OnlyContain(b => b.Feed == Narrow.Feed);
    }

    [Fact]
    public async Task LoadAsync_ShouldLeaveTodayUncached_AndLoadItTheNextDay_WhenTheRangeReachesToday()
    {
        var from = new DateOnly(2026, 6, 22);
        var today = new DateOnly(2026, 7, 1);
        var market = Market();

        var first = await LoadAsync("UMBR", from, today, Narrow, market: market);

        market.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal)).Should().Equal("bars UMBR 2026-06-22 2026-06-30");
        first.Data.Tickers.Single().DataTo.Should().Be(new DateOnly(2026, 6, 30));
        first.History.OptionBars.Should().NotBeEmpty().And.OnlyContain(b => b.Date < today);
        await using (var db = database.NewContext())
        {
            (await db.BacktestUnderlyingBars.AnyAsync(b => b.Underlying == "UMBR" && b.Date >= today)).Should().BeFalse();
            (await db.BacktestOptionBars.AnyAsync(b => b.Underlying == "UMBR" && b.Date >= today)).Should().BeFalse();
            (await db.BacktestDataLoads.SingleAsync(l => l.Underlying == "UMBR")).LastDate.Should().Be(new DateOnly(2026, 6, 30));
        }

        var nextDay = Now.AddDays(1);
        var later = Market(nextDay);
        var second = await LoadAsync("UMBR", from, today, Narrow, market: later, now: nextDay);

        later.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal)).Should().Equal("bars UMBR 2026-07-01 2026-07-01");
        second.Data.Tickers.Single().Should().Match<BacktestTickerData>(t => t.DataTo == today && !t.FromCache);
        second.History.OptionBars.Should().Contain(b => b.Date == today);
    }

    [Fact]
    public async Task LoadAsync_ShouldSolveWithADividendAnnouncedAfterTheRange_ButKeepItOnlyOnceTheRangeReachesItsExDate()
    {
        var ticker = await DividendPayerAsync();
        await ClearAsync(ticker);
        var exDate = new DateOnly(2026, 2, 16); // the synthetic dividends go ex on the business day from the 15th of February
        var from = new DateOnly(2026, 2, 2);

        var before = await LoadAsync(ticker, from, new DateOnly(2026, 2, 13), Narrow);

        before.History.Dividends.Should().BeEmpty();
        // Its IVs are solved with the dividend announced after the range, which an IV without it would miss.
        var cash = (await Market().GetCorporateActionsAsync(Ticker.Parse(ticker), exDate, exDate, CancellationToken.None))
            .Dividends.Single().CashPerShare;
        var spanning = before.History.OptionBars.First(b => b.Expiry >= exDate && b.ImpliedVolatility is not null);
        var day = new OptionDay(spanning.Right, spanning.Strike, spanning.Expiry, spanning.Date, spanning.Close,
            spanning.TradeCount, spanning.UnderlyingClose);
        var withDividend = BarGreeks.Solve(day, (double)spanning.RiskFreeRate!.Value, [new ExDividend(exDate, cash)]).ImpliedVolatility!.Value;
        var withoutDividend = BarGreeks.Solve(day, (double)spanning.RiskFreeRate!.Value, []).ImpliedVolatility!.Value;
        spanning.ImpliedVolatility!.Value.Should().BeApproximately(withDividend, 0.000001m);
        Math.Abs(withoutDividend - withDividend).Should().BeGreaterThan(0.0001m, "the dividend moves the IV");
        await using (var db = database.NewContext())
        {
            (await db.BacktestDividends.AnyAsync(d => d.Underlying == ticker)).Should().BeFalse("it has not gone ex in the range");
        }

        var through = new DateOnly(2026, 2, 27);
        var loaded = await LoadAsync(ticker, from, through, Narrow);

        loaded.History.Dividends.Should().ContainSingle().Which.ExDate.Should().Be(exDate);
        await using (var db = database.NewContext())
        {
            // A read keeps the dividends that go ex from its first session on: one that went ex the day before is not its.
            var reader = Loader(db, Market());
            (await reader.ReadAsync(ticker, exDate, through, 30, Narrow, CancellationToken.None)).Dividends.Should().ContainSingle();
            (await reader.ReadAsync(ticker, exDate.AddDays(1), through, 30, Narrow, CancellationToken.None)).Dividends.Should().BeEmpty();
        }

        loaded.History.OptionBars.Should().Contain(b => b.Date < exDate && b.Expiry >= exDate && b.ImpliedVolatility != null);
        await AssertSameAsAStraightLoadAsync(ticker, loaded, from, through, Narrow);
    }

    [Fact]
    public async Task LoadAsync_ShouldMatchAStraightLoad_WhenAGapSitsBetweenTwoSeparateLoads()
    {
        await ClearAsync("ACME");
        var from = new DateOnly(2026, 1, 5);
        var to = new DateOnly(2026, 4, 30);
        await LoadAsync("ACME", from, new DateOnly(2026, 2, 6), Narrow);
        await LoadAsync("ACME", new DateOnly(2026, 3, 2), to, Narrow);

        var loaded = await LoadAsync("ACME", from, to, Narrow);

        await AssertSameAsAStraightLoadAsync("ACME", loaded, from, to, Narrow);
    }

    [Fact]
    public async Task ReadAsync_ShouldMatchAStraightLoad_WhenAnAdjacentLoadEndsTheDayBefore()
    {
        await ClearAsync("WHLX");
        var blockFrom = new DateOnly(2026, 1, 5);
        var blockTo = new DateOnly(2026, 3, 31);
        await LoadAsync("WHLX", blockFrom, new DateOnly(2026, 1, 30), Narrow);
        await LoadAsync("WHLX", new DateOnly(2026, 1, 31), blockTo, Narrow);

        await AssertUnionMatchesStraightLoadAsync("WHLX", blockFrom, blockTo, Narrow);
    }

    [Fact]
    public async Task ReadAsync_ShouldMatchAStraightLoad_WhenAnAdjacentLoadStartsTheDayAfter()
    {
        await ClearAsync("WHLX");
        var blockFrom = new DateOnly(2026, 1, 5);
        var blockTo = new DateOnly(2026, 5, 29);
        await LoadAsync("WHLX", new DateOnly(2026, 5, 1), blockTo, Narrow);
        await LoadAsync("WHLX", blockFrom, new DateOnly(2026, 4, 30), Narrow);

        await AssertUnionMatchesStraightLoadAsync("WHLX", blockFrom, blockTo, Narrow);
    }

    public static IEnumerable<object[]> TwoLoadSeeds()
    {
        for (var i = 0; i < 8; i++)
        {
            yield return [24000 + i];
        }
    }

    [Theory]
    [MemberData(nameof(TwoLoadSeeds))]
    public async Task LoadAsync_ShouldMatchAStraightLoad_WhenASeededPairOfLoadsLeavesAGap(int seed)
    {
        var random = new Random(seed);
        var from = new DateOnly(2026, 1, 5).AddDays(random.Next(0, 20));
        var to = from.AddDays(50 + random.Next(0, 40));
        var firstEnd = from.AddDays(8 + random.Next(0, 12));
        var secondStart = firstEnd.AddDays(3 + random.Next(0, 8));

        await ClearAsync("STRK");
        await LoadAsync("STRK", from, firstEnd, Narrow);
        await LoadAsync("STRK", secondStart, to, Narrow);
        var loaded = await LoadAsync("STRK", from, to, Narrow);

        await AssertSameAsAStraightLoadAsync("STRK", loaded, from, to, Narrow);
    }

    [Fact]
    public async Task LoadAsync_ShouldMatchAStraightLoad_WhenTheRequestHasAGapOnBothSidesOfALoad()
    {
        await ClearAsync("ACME");
        var middleFrom = new DateOnly(2026, 2, 2);
        var middleTo = new DateOnly(2026, 2, 13);
        var requestFrom = new DateOnly(2026, 1, 5);
        var requestTo = new DateOnly(2026, 5, 29);
        await LoadAsync("ACME", middleFrom, middleTo, Narrow);
        var market = Market();

        var loaded = await LoadAsync("ACME", requestFrom, requestTo, Narrow, market: market);

        market.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal)).Should().Equal(
            "bars ACME 2026-01-05 2026-02-01",
            "bars ACME 2026-02-14 2026-05-29");
        var again = Market();
        await LoadAsync("ACME", requestFrom, requestTo, Narrow, market: again);
        again.Calls.Should().BeEmpty();
        await AssertSameAsAStraightLoadAsync("ACME", loaded, requestFrom, requestTo, Narrow);
    }

    public static IEnumerable<object[]> GapSeeds()
    {
        for (var i = 0; i < 4; i++)
        {
            yield return [23000 + i, false];
            yield return [23000 + i, true];
        }
    }

    [Theory]
    [MemberData(nameof(GapSeeds))]
    public async Task LoadAsync_ShouldMatchAStraightLoad_WhenASeededMiddleLoadSitsInsideTheRequest(int seed, bool widerMiddle)
    {
        var random = new Random(seed);
        var middleFrom = new DateOnly(2026, 2, 2).AddDays(random.Next(0, 30));
        var middleTo = middleFrom.AddDays(4 + random.Next(0, 15));
        var requestFrom = middleFrom.AddDays(-(8 + random.Next(0, 20)));
        var requestTo = middleTo.AddDays(8 + random.Next(0, 25));
        if (requestTo > new DateOnly(2026, 6, 26))
        {
            requestTo = new DateOnly(2026, 6, 26);
        }

        await ClearAsync("WHLX");
        await LoadAsync("WHLX", middleFrom, middleTo, widerMiddle ? Wide : Narrow);
        var loaded = await LoadAsync("WHLX", requestFrom, requestTo, Narrow);

        await AssertSameAsAStraightLoadAsync("WHLX", loaded, requestFrom, requestTo, Narrow);
    }

    [Fact]
    public async Task LoadAsync_ShouldNotRefetchTheCoveredDay_WhenALoadEndsOnTheRequestStart()
    {
        await ClearAsync("WHLX");
        await LoadAsync("WHLX", From, new DateOnly(2026, 3, 6), Narrow);
        var market = Market();

        await LoadAsync("WHLX", new DateOnly(2026, 3, 6), new DateOnly(2026, 3, 13), Narrow, market: market);

        market.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal)).Should().Equal("bars WHLX 2026-03-07 2026-03-13");
    }

    [Fact]
    public async Task LoadAsync_ShouldNotAskForAWeekend_WhenTheGapStartsOnSaturday()
    {
        await ClearAsync("WHLX");
        await LoadAsync("WHLX", From, new DateOnly(2026, 3, 6), Narrow);
        var market = Market();

        await LoadAsync("WHLX", new DateOnly(2026, 3, 7), new DateOnly(2026, 3, 10), Narrow, market: market);

        OptionRanges(market).Should().OnlyContain(range => IsWeekday(range.First));
    }

    [Fact]
    public async Task LoadAsync_ShouldKeepTheNarrowerLoad_WhenAWiderLoadCoversOnlyItsEnd()
    {
        await ClearAsync("WHLX");
        await LoadAsync("WHLX", From, new DateOnly(2026, 3, 27), Narrow);
        await LoadAsync("WHLX", new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 20), Wide);
        var market = Market();

        await LoadAsync("WHLX", From, new DateOnly(2026, 3, 6), Narrow, market: market);

        market.Calls.Should().BeEmpty();
        await using var db = database.NewContext();
        (await db.BacktestDataLoads.AnyAsync(l => l.Underlying == "WHLX" && l.StrikeBandPercent == Narrow.StrikeBandPercent
            && l.FirstDate == From)).Should().BeTrue();
    }

    [Fact]
    public async Task LoadAsync_ShouldSumTheMergedLoad_WhenAGapIsJoinedToAnEarlierLoad()
    {
        await ClearAsync("WHLX");
        await LoadAsync("WHLX", From, new DateOnly(2026, 3, 6), Narrow);
        int firstBars;
        await using (var db = database.NewContext())
        {
            await db.Database.ExecuteSqlAsync($"""UPDATE "BacktestDataLoad" SET "Freshness" = 'Live' WHERE "Underlying" = 'WHLX'""");
            firstBars = await db.BacktestDataLoads.Where(l => l.Underlying == "WHLX").Select(l => l.OptionBarCount).SingleAsync();
        }

        await LoadAsync("WHLX", From, To, Narrow);

        await using var read = database.NewContext();
        var merged = await read.BacktestDataLoads.SingleAsync(l => l.Underlying == "WHLX");
        merged.FirstDate.Should().Be(From);
        merged.LastDate.Should().Be(To);
        merged.Freshness.Should().Be(DataFreshness.Simulated);
        merged.OptionBarCount.Should().BeGreaterThan(firstBars);
        merged.ContractCount.Should().BePositive();
    }

    [Fact]
    public async Task LoadAsync_ShouldKeepEachFeedsDividends_WhenTheFeedChanges()
    {
        await ClearAsync("ACME");
        var from = new DateOnly(2026, 2, 2);
        var to = new DateOnly(2026, 2, 27);
        var synthetic = await LoadAsync("ACME", from, to, Narrow);
        var cash = synthetic.History.Dividends.Select(d => d.Cash).ToList();
        cash.Should().NotBeEmpty();

        var doubled = Market();
        doubled.ReshapeActions = actions => actions with
        {
            Dividends = actions.Dividends.Select(d => d with { CashPerShare = d.CashPerShare * 2 }).ToList(),
        };
        var other = Narrow with { Feed = "alpaca:sip/opra" };
        await LoadAsync("ACME", from, to, other, market: doubled);

        await using var db = database.NewContext();
        var reader = Loader(db, Market());
        var syntheticRead = await reader.ReadAsync("ACME", from, to, 30, Narrow, CancellationToken.None);
        var alpacaRead = await reader.ReadAsync("ACME", from, to, 30, other, CancellationToken.None);
        syntheticRead.Dividends.Select(d => d.Cash).Should().Equal(cash);
        syntheticRead.Dividends.Should().OnlyContain(d => d.Feed == BacktestFeeds.Synthetic);
        alpacaRead.Dividends.Select(d => d.Cash).Should().Equal(cash.Select(c => c * 2));
        alpacaRead.Dividends.Should().OnlyContain(d => d.Feed == other.Feed);
        var exDate = syntheticRead.Dividends[0].ExDate;
        var left = syntheticRead.OptionBars.First(b => b.ImpliedVolatility is not null && b.Expiry >= exDate);
        var right = alpacaRead.OptionBars.Single(b => b.Expiry == left.Expiry && b.Right == left.Right && b.Strike == left.Strike && b.Date == left.Date);
        right.ImpliedVolatility.Should().NotBe(left.ImpliedVolatility);
    }

    [Fact]
    public async Task LoadAsync_ShouldKeepTheLastOptionBar_WhenTheProviderReturnsItTwice()
    {
        await ClearAsync("WHLX");
        var market = Market();
        market.ReshapeOptionBars = bars =>
        [
            .. bars.Select(b => b with { Close = 1.11m }),
            .. bars.Select(b => b with { Close = 2.22m }),
        ];

        var act = async () => await LoadAsync("WHLX", From, To, Narrow, market: market);

        await act.Should().NotThrowAsync();
        await using var db = database.NewContext();
        var traded = await db.BacktestOptionBars.Where(b => b.Underlying == "WHLX" && !b.NoTrade).ToListAsync();
        traded.Should().NotBeEmpty().And.OnlyContain(b => b.Close == 2.22m);
        var stored = await db.BacktestOptionBars.CountAsync(b => b.Underlying == "WHLX");
        (await db.BacktestDataLoads.SingleAsync(l => l.Underlying == "WHLX")).OptionBarCount.Should().Be(stored);
    }

    // A provider that repeats an underlying session no longer aborts the load: the last bar in its order is the one
    // stored and the one every option bar is solved against, as for a repeated option bar. History's and the
    // scanner's reads keep the same one.
    [Fact]
    public async Task LoadAsync_ShouldKeepTheLastSession_WhenTheProviderReturnsItTwice()
    {
        await ClearAsync("WHLX");
        var market = Market();
        market.ReshapeDailyBars = bars =>
        [
            .. bars.Select(b => b with { Close = b.Close + 1m }),
            .. bars,
        ];

        var act = async () => await LoadAsync("WHLX", From, To, Narrow, market: market);

        await act.Should().NotThrowAsync();
        var plain = Market();
        var expected = (await plain.GetDailyBarsAsync(Ticker.Parse("WHLX"), From, To, CancellationToken.None))
            .ToDictionary(b => b.Date, b => b.Close);
        await using var db = database.NewContext();
        var sessions = await db.BacktestUnderlyingBars.Where(b => b.Underlying == "WHLX").ToListAsync();
        sessions.Should().NotBeEmpty().And.OnlyContain(b => b.Close == expected[b.Date]);
        var bars = await db.BacktestOptionBars.Where(b => b.Underlying == "WHLX").ToListAsync();
        bars.Should().NotBeEmpty().And.OnlyContain(b => b.UnderlyingClose == expected[b.Date]);
    }

    [Fact]
    public async Task ReadDailyBarsAsync_ShouldKeepTheLastSession_WhenTheProviderReturnsItTwice()
    {
        await ClearAsync("WHLX");
        var market = Market();
        market.ReshapeDailyBars = bars =>
        [
            .. bars.Select(b => b with { Close = b.Close + 1m }),
            .. bars,
        ];
        var expected = (await Market().GetDailyBarsAsync(Ticker.Parse("WHLX"), From, To, CancellationToken.None))
            .Select(b => (b.Date, b.Close)).ToList();

        await using var db = database.NewContext();
        var read = await Loader(db, market).ReadDailyBarsAsync(Ticker.Parse("WHLX"), From, To, Narrow.Feed, CancellationToken.None);

        read.Select(b => (b.Date, b.Close)).Should().Equal(expected);
    }

    [Fact]
    public async Task LoadAsync_ShouldStoreEveryColumnTheProviderReturned()
    {
        await ClearAsync("WHLX");
        var market = Market();
        market.ReshapeDailyBars = bars => bars.Select(b => b with
        {
            Open = 11.11m,
            High = 22.22m,
            Low = 5.55m,
            Provenance = b.Provenance with { Freshness = Freshness.Delayed },
        }).ToList();
        market.ReshapeOptionBars = bars => bars.Select(b => b with
        {
            Volume = 999,
            TradeCount = 7,
            Provenance = b.Provenance with { Freshness = Freshness.Delayed },
        }).ToList();

        await LoadAsync("WHLX", From, To, Narrow, market: market);

        await using var db = database.NewContext();
        var session = await db.BacktestUnderlyingBars.Where(b => b.Underlying == "WHLX").OrderBy(b => b.Date).FirstAsync();
        session.Should().BeEquivalentTo(new
        {
            Underlying = "WHLX",
            session.Date,
            Open = 11.11m,
            High = 22.22m,
            Low = 5.55m,
            session.Close,
            Freshness = DataFreshness.Delayed,
            Feed = Narrow.Feed,
        }, o => o.ExcludingMissingMembers());
        var bar = await db.BacktestOptionBars.Where(b => b.Underlying == "WHLX" && !b.NoTrade).FirstAsync();
        var sameDay = await db.BacktestUnderlyingBars.SingleAsync(b => b.Underlying == "WHLX" && b.Date == bar.Date);
        bar.Underlying.Should().Be("WHLX");
        (bar.Expiry >= bar.Date).Should().BeTrue();
        bar.Right.ToString().Should().BeOneOf("Put", "Call");
        bar.Strike.Should().BePositive();
        bar.Close.Should().BePositive();
        bar.Volume.Should().Be(999);
        bar.TradeCount.Should().Be(7);
        bar.UnderlyingClose.Should().Be(sameDay.Close);
        bar.RiskFreeRate.Should().Be(Narrow.RiskFreeRate);
        bar.ImpliedVolatility.Should().NotBeNull();
        bar.Delta.Should().NotBeNull();
        bar.Freshness.Should().Be(DataFreshness.Delayed);
        bar.Feed.Should().Be(Narrow.Feed);
        bar.NoTrade.Should().BeFalse();
    }

    [Fact]
    public async Task LoadAsync_ShouldReplaceANoTradeRow_WhenALaterLoadFindsATrade()
    {
        await ClearAsync("WHLX");
        var quiet = Market();
        quiet.ReshapeOptionBars = _ => [];
        await LoadAsync("WHLX", From, To, Narrow, market: quiet);
        await using (var db = database.NewContext())
        {
            (await db.BacktestOptionBars.CountAsync(b => b.Underlying == "WHLX" && b.NoTrade)).Should().BePositive();
        }

        var reloaded = await LoadAsync("WHLX", From, To, Narrow with { RiskFreeRate = 0.08m });

        reloaded.History.OptionBars.Should().NotBeEmpty().And.OnlyContain(b => !b.NoTrade);
        await using var read = database.NewContext();
        var traded = await read.BacktestOptionBars.Where(b => b.Underlying == "WHLX" && !b.NoTrade).ToListAsync();
        traded.Should().NotBeEmpty().And.OnlyContain(b => b.Close > 0 && b.RiskFreeRate == 0.08m);
    }

    [Fact]
    public async Task LoadAsync_ShouldHoldTheTickerLock_WhileItWrites()
    {
        await ClearAsync("WHLX");
        await using var gate = new NpgsqlConnection(database.ConnectionString);
        await gate.OpenAsync();
        await using var gateTx = await gate.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand("LOCK TABLE \"BacktestUnderlyingBar\" IN SHARE ROW EXCLUSIVE MODE", gate, gateTx))
        {
            await hold.ExecuteNonQueryAsync();
        }

        var day = new DateOnly(2026, 3, 2);
        var load = LoadAsync("WHLX", day, day, Narrow);
        bool seen;
        try
        {
            seen = await WaitUntilTheWriteHoldsTheLockAsync();
        }
        finally
        {
            await gateTx.CommitAsync();
        }

        seen.Should().BeTrue("the insert holds the ticker advisory lock");
        await load;
        await using var db = database.NewContext();
        (await db.BacktestUnderlyingBars.CountAsync(b => b.Underlying == "WHLX")).Should().BePositive();
        (await db.BacktestDataLoads.CountAsync(l => l.Underlying == "WHLX")).Should().Be(1);
    }

    [Fact]
    public async Task MigrateDown_ShouldClearTheCache_WhenBothFeedsAreCached()
    {
        await using var db = database.NewContext();
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM "BacktestOptionBar" WHERE "Underlying" = 'ZZZZ';
            DELETE FROM "BacktestUnderlyingBar" WHERE "Underlying" = 'ZZZZ';
            DELETE FROM "BacktestDividend" WHERE "Underlying" = 'ZZZZ';
            DELETE FROM "BacktestDataLoad" WHERE "Underlying" = 'ZZZZ';
            INSERT INTO "BacktestUnderlyingBar"
                ("Underlying", "Date", "Open", "High", "Low", "Close", "Freshness", "Feed")
            VALUES
                ('ZZZZ', DATE '2026-03-02', 1, 1, 1, 1, 'Simulated', 'iex/indicative'),
                ('ZZZZ', DATE '2026-03-02', 1, 1, 1, 1, 'Simulated', 'synthetic');
            INSERT INTO "BacktestDividend" ("Underlying", "ExDate", "Cash", "Feed")
            VALUES ('ZZZZ', DATE '2026-03-02', 0.25, 'synthetic');
            INSERT INTO "BacktestOptionBar"
                ("Underlying", "Expiry", "Right", "Strike", "Date", "Close", "Volume", "TradeCount",
                 "UnderlyingClose", "RiskFreeRate", "Freshness", "Feed", "NoTrade")
            VALUES ('ZZZZ', DATE '2026-03-20', 'Put', 10, DATE '2026-03-02', 1, 2, 3, 4, 0.04, 'Simulated', 'synthetic', false);
            INSERT INTO "BacktestDataLoad"
                ("Underlying", "FirstDate", "LastDate", "MaxDaysToExpiry", "StrikeBandPercent", "RiskFreeRate",
                 "Feed", "LoadedAt", "Freshness", "ContractCount", "OptionBarCount", "UnknownCount")
            VALUES ('ZZZZ', DATE '2026-03-02', DATE '2026-03-13', 30, 10, 0.04, 'synthetic',
                    TIMESTAMPTZ '2026-03-01T00:00:00Z', 'Simulated', 1, 1, 0);
            """);
        try
        {
            await db.Database.MigrateAsync("20261201193208_BacktestResults");

            foreach (var sql in new[]
            {
                """SELECT "Underlying" AS "Value" FROM "BacktestUnderlyingBar" WHERE "Underlying" = 'ZZZZ'""",
                """SELECT "Underlying" AS "Value" FROM "BacktestOptionBar" WHERE "Underlying" = 'ZZZZ'""",
                """SELECT "Underlying" AS "Value" FROM "BacktestDividend" WHERE "Underlying" = 'ZZZZ'""",
                """SELECT "Underlying" AS "Value" FROM "BacktestDataLoad" WHERE "Underlying" = 'ZZZZ'""",
            })
            {
                (await db.Database.SqlQueryRaw<string>(sql).ToListAsync()).Should().BeEmpty();
            }

            (await db.Database.SqlQueryRaw<string>(
                """SELECT column_name AS "Value" FROM information_schema.columns WHERE table_name = 'BacktestUnderlyingBar' AND column_name = 'Feed'""")
                .ToListAsync()).Should().BeEmpty();

            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "BacktestUnderlyingBar"
                    ("Underlying", "Date", "Open", "High", "Low", "Close", "Freshness")
                VALUES ('ZZZZ', DATE '2026-03-02', 1, 1, 1, 1, 'Simulated')
                """);
            await db.Database.MigrateAsync();
            (await db.BacktestUnderlyingBars.CountAsync(b => b.Underlying == "ZZZZ")).Should().Be(0);
        }
        finally
        {
            await db.Database.MigrateAsync();
        }
    }

    // One round trip. Postgres waits, at 50ms steps, until the insert is blocked on the table lock while holding
    // the ticker lock, and gives up after 4 seconds.
    private async Task<bool> WaitUntilTheWriteHoldsTheLockAsync()
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            DO $$
            DECLARE
                seen boolean := false;
                step integer := 0;
            BEGIN
                WHILE step < 80 AND NOT seen LOOP
                    SELECT EXISTS (
                        SELECT 1
                        FROM pg_locks waiting
                        JOIN pg_class locked ON locked.oid = waiting.relation
                        JOIN pg_locks held ON held.pid = waiting.pid
                        WHERE NOT waiting.granted
                          AND locked.relname = 'BacktestUnderlyingBar'
                          AND held.locktype = 'advisory'
                          AND held.granted)
                    INTO seen;
                    IF NOT seen THEN
                        PERFORM pg_sleep(0.05);
                    END IF;
                    step := step + 1;
                END LOOP;
                IF NOT seen THEN
                    RAISE EXCEPTION 'advisory lock not observed';
                END IF;
            END $$;
            """, connection);
        command.CommandTimeout = 8;
        try
        {
            await command.ExecuteNonQueryAsync();
            return true;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException)
        {
            return false;
        }
    }

    private static bool IsWeekday(DateOnly day) => day.DayOfWeek != DayOfWeek.Saturday && day.DayOfWeek != DayOfWeek.Sunday;

    private static List<(DateOnly First, DateOnly Last)> OptionRanges(RecordingMarket market) =>
        market.Calls.Where(call => call.StartsWith("option ", StringComparison.Ordinal))
            .Select(call =>
            {
                var parts = call.Split(' ');
                return (DateOnly.Parse(parts[^2], CultureInfo.InvariantCulture), DateOnly.Parse(parts[^1], CultureInfo.InvariantCulture));
            })
            .ToList();

    private static async Task<string> DividendPayerAsync()
    {
        var market = Market();
        foreach (var asset in await market.GetOptionableAssetsAsync(CancellationToken.None))
        {
            var actions = await market.GetCorporateActionsAsync(asset.Ticker, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28),
                CancellationToken.None);
            if (actions.Dividends.Count > 0)
            {
                return asset.Ticker.Value;
            }
        }

        throw new InvalidOperationException("No synthetic ticker pays a dividend.");
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
