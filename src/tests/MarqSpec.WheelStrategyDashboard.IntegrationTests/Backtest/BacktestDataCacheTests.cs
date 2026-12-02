using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Backtest;

// reference: REQUIREMENTS.md FR-13, D-10;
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
    public async Task LoadAsync_ShouldLoadTheWholeRange_AndReadWhatAStraightLoadWould_WhenTheCacheBeginsInsideIt()
    {
        await LoadAsync("TYRL", new DateOnly(2026, 3, 9), To, Narrow);
        var market = Market();

        var loaded = await LoadAsync("TYRL", From, To, Narrow, market: market);

        market.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal)).Should().Equal("bars TYRL 2026-03-02 2026-03-13");
        await using (var db = database.NewContext())
        {
            (await db.BacktestDataLoads.Where(l => l.Underlying == "TYRL").Select(l => new { l.FirstDate, l.LastDate }).ToListAsync())
                .Should().ContainSingle().Which.Should().Be(new { FirstDate = From, LastDate = To }, "the load inside it is covered now");
        }

        await AssertSameAsAStraightLoadAsync("TYRL", loaded, From, To, Narrow);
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
        var withDividend = BarGreeks.Solve(day, (double)spanning.RiskFreeRate, [new ExDividend(exDate, cash)]).ImpliedVolatility!.Value;
        var withoutDividend = BarGreeks.Solve(day, (double)spanning.RiskFreeRate, []).ImpliedVolatility!.Value;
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
