using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using CoreRight = MarqSpec.WheelStrategyDashboard.Core.Wheel.OptionRight;
using ProviderRight = MarqSpec.WheelStrategyDashboard.Providers.OptionRight;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Backtest;

// reference: REQUIREMENTS.md FR-13, D-21;
// A load that does not match an earlier, narrower load next to it never carries that load's contracts across, so a
// request both loads cover can hold a contract from its first session in the band with no bars after the earlier
// load ends. Each test seeds loads in an order that leaves that hole, reads the request through the cache, clears the
// ticker, loads the request straight, and compares bar for bar. History's and the scanner's reads go through the same
// cache, so they are compared the same way. The class has a database of its own.
[Trait("Deployment", "None")]
public sealed class BacktestCacheCarryTests(MigratedDatabaseFixture database) : IClassFixture<MigratedDatabaseFixture>
{
    // Wednesday 2026-07-01, 11:30 in New York.
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 15, 30, 0, TimeSpan.Zero);
    private static readonly BacktestDataSettings Narrow = new(StrikeBandPercent: 10m);
    private static readonly BacktestDataSettings Wide = new(StrikeBandPercent: 30m);
    private static readonly DateOnly January = new(2026, 1, 5);
    // The loads meet with no day between them, weekends included, so the request has no gap and calls no provider.
    private static readonly DateOnly JanuaryEnd = new(2026, 1, 31);
    private static readonly DateOnly February = new(2026, 2, 1);
    private static readonly DateOnly FebruaryEnd = new(2026, 2, 28);
    private static readonly DateOnly March = new(2026, 3, 1);
    private static readonly DateOnly MarchEnd = new(2026, 3, 27);

    private static RecordingMarket Market() =>
        new(new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions()), new FixedClock(Now)));

    private static BacktestDataLoader Loader(WheelDbContext db, IMarketDataProvider market) =>
        new(db, market, new FixedClock(Now), NullLogger<BacktestDataLoader>.Instance);

    private async Task<(BacktestData Data, BacktestHistory History)> LoadAsync(string ticker, DateOnly from, DateOnly to,
        BacktestDataSettings settings, int maxDaysToExpiry, RecordingMarket? market = null)
    {
        await using var db = database.NewContext();
        var loader = Loader(db, market ?? Market());
        var data = await loader.LoadAsync([ticker], from, to, maxDaysToExpiry, settings, CancellationToken.None);
        return (data, await loader.ReadAsync(ticker, from, to, maxDaysToExpiry, settings, CancellationToken.None));
    }

    // The issue's order: the narrow load first, then one with a longer days to expiry that does not match it.
    [Fact]
    public async Task LoadAsync_ShouldMatchAStraightLoad_WhenANarrowLoadIsFollowedByAWiderOneAfterIt()
    {
        await ClearAsync("WHLX");
        await LoadAsync("WHLX", January, JanuaryEnd, Narrow, 30);
        await LoadAsync("WHLX", February, FebruaryEnd, Narrow, 60);
        var market = Market();

        var loaded = await LoadAsync("WHLX", January, FebruaryEnd, Narrow, 30, market);

        market.Calls.Should().NotContain(c => c.StartsWith("bars ", StringComparison.Ordinal),
            "both loads match the request, so its sessions are covered");
        await AssertSameAsAStraightLoadAsync("WHLX", loaded, January, FebruaryEnd, Narrow, 30);
    }

    // The same hole with the dates the other way round: the narrow load of the later dates comes first, and the wider
    // load of the earlier dates does not match it, so it stops its contracts at its own end.
    [Fact]
    public async Task LoadAsync_ShouldMatchAStraightLoad_WhenAWiderLoadOfEarlierDatesFollowsANarrowOne()
    {
        await ClearAsync("ACME");
        await LoadAsync("ACME", February, FebruaryEnd, Narrow, 30);
        await LoadAsync("ACME", January, JanuaryEnd, Wide, 60);

        var loaded = await LoadAsync("ACME", January, FebruaryEnd, Narrow, 30);

        await AssertSameAsAStraightLoadAsync("ACME", loaded, January, FebruaryEnd, Narrow, 30);
    }

    public static IEnumerable<object[]> ThreeLoadOrders()
    {
        int[][] orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        return orders.Select(order => new object[] { order[0], order[1], order[2] });
    }

    // Three loads, each of one month and each with settings the request's are within, in every order.
    [Theory]
    [MemberData(nameof(ThreeLoadOrders))]
    public async Task LoadAsync_ShouldMatchAStraightLoad_WhenThreeLoadsAreSeededInAnyOrder(int first, int second, int third)
    {
        (DateOnly From, DateOnly To, BacktestDataSettings Settings, int Days)[] loads =
        [
            (January, JanuaryEnd, Narrow, 30),
            (February, FebruaryEnd, Narrow, 60),
            (March, MarchEnd, Wide, 45),
        ];
        await ClearAsync("STRK");
        foreach (var index in new[] { first, second, third })
        {
            await LoadAsync("STRK", loads[index].From, loads[index].To, loads[index].Settings, loads[index].Days);
        }

        var loaded = await LoadAsync("STRK", January, MarchEnd, Narrow, 30);

        await AssertSameAsAStraightLoadAsync("STRK", loaded, January, MarchEnd, Narrow, 30);
    }

    // A second read of the filled request needs nothing more from the provider.
    [Fact]
    public async Task LoadAsync_ShouldNotCallTheProvider_WhenTheCarriedBarsWereFilledBefore()
    {
        await ClearAsync("INIT");
        await LoadAsync("INIT", January, JanuaryEnd, Narrow, 30);
        await LoadAsync("INIT", February, FebruaryEnd, Narrow, 60);
        await LoadAsync("INIT", January, FebruaryEnd, Narrow, 30);
        var market = Market();

        var again = await LoadAsync("INIT", January, FebruaryEnd, Narrow, 30, market);

        market.Calls.Should().BeEmpty();
        again.Data.Tickers.Single().FromCache.Should().BeTrue();
    }

    // History's put paths and the scanner read one contract's bars and the underlying's sessions through the cache the
    // backtest loads fill; after the narrow-then-wider loads, they read what they would from an empty cache.
    [Fact]
    public async Task ReadOptionBarsAndDailyBars_ShouldMatchAStraightRead_AfterANarrowLoadAndAWiderOne()
    {
        await ClearAsync("GLBX");
        await LoadAsync("GLBX", January, JanuaryEnd, Narrow, 30);
        await LoadAsync("GLBX", February, FebruaryEnd, Narrow, 60);
        var contracts = await ContractsAsync("GLBX", January, FebruaryEnd, Narrow, 30);
        var cached = await HistoryReadsAsync("GLBX", contracts, January, FebruaryEnd);

        await ClearAsync("GLBX");
        var straight = await HistoryReadsAsync("GLBX", contracts, January, FebruaryEnd);

        cached.Sessions.Should().NotBeEmpty();
        cached.Sessions.Should().Equal(straight.Sessions);
        cached.Bars.Should().NotBeEmpty();
        cached.Bars.Should().BeEquivalentTo(straight.Bars, o => o.WithStrictOrdering());
    }

    // History's reads in between store bars with no rate; the backtest read after them still matches a straight load.
    [Fact]
    public async Task LoadAsync_ShouldMatchAStraightLoad_WhenHistoryReadTheCarriedContractsInBetween()
    {
        await ClearAsync("WAYN");
        await LoadAsync("WAYN", January, JanuaryEnd, Narrow, 30);
        await LoadAsync("WAYN", February, FebruaryEnd, Narrow, 60);
        var contracts = await ContractsAsync("WAYN", January, FebruaryEnd, Narrow, 30);
        await HistoryReadsAsync("WAYN", contracts, January, FebruaryEnd);

        var loaded = await LoadAsync("WAYN", January, FebruaryEnd, Narrow, 30);

        await AssertSameAsAStraightLoadAsync("WAYN", loaded, January, FebruaryEnd, Narrow, 30);
    }

    // Every contract the seeded loads stored at the request's rate whose days to expiry reach into the request.
    private async Task<List<OptionSymbol>> ContractsAsync(string ticker, DateOnly from, DateOnly to,
        BacktestDataSettings settings, int maxDaysToExpiry)
    {
        var root = Ticker.Parse(ticker);
        await using var db = database.NewContext();
        var stored = await db.BacktestOptionBars.AsNoTracking()
            .Where(b => b.Underlying == ticker && b.Date >= from && b.Date <= to && b.RiskFreeRate == settings.RiskFreeRate)
            .Select(b => new { b.Expiry, b.Right, b.Strike })
            .Distinct()
            .ToListAsync();
        return stored
            .OrderBy(c => c.Expiry).ThenBy(c => c.Right).ThenBy(c => c.Strike)
            .Select(c => OptionSymbol.Create(root, c.Expiry, c.Right == CoreRight.Put ? ProviderRight.Put : ProviderRight.Call, c.Strike))
            .Where(c => c.Expiry.AddDays(-maxDaysToExpiry) <= to)
            .ToList();
    }

    private async Task<(List<(DateOnly Date, decimal Close)> Sessions, List<object> Bars)> HistoryReadsAsync(string ticker,
        IReadOnlyList<OptionSymbol> contracts, DateOnly from, DateOnly to)
    {
        await using var db = database.NewContext();
        var loader = Loader(db, Market());
        var sessions = (await loader.ReadDailyBarsAsync(Ticker.Parse(ticker), from, to, Narrow.Feed, CancellationToken.None))
            .Select(b => (b.Date, b.Close)).ToList();
        var bars = new List<object>();
        foreach (var contract in contracts)
        {
            var read = await loader.ReadOptionBarsAsync(contract, from, to, Narrow.Feed, CancellationToken.None);
            bars.AddRange(read.Select(b => (object)new
            {
                Contract = contract.ToString(),
                b.Date,
                b.Close,
                b.Volume,
                b.TradeCount,
                b.Provenance.Freshness,
            }));
        }

        return (sessions, bars);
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
        DateOnly from, DateOnly to, BacktestDataSettings settings, int maxDaysToExpiry)
    {
        await ClearAsync(ticker);
        var straight = await LoadAsync(ticker, from, to, settings, maxDaysToExpiry);

        loaded.History.OptionBars.Should().NotBeEmpty();
        Values(loaded.History).Should().BeEquivalentTo(Values(straight.History), o => o.WithStrictOrdering());
        loaded.Data.Tickers.Single().Should().Be(straight.Data.Tickers.Single() with { FromCache = loaded.Data.Tickers.Single().FromCache });
    }

    private async Task ClearAsync(string ticker)
    {
        await using var db = database.NewContext();
        await db.BacktestOptionBars.Where(b => b.Underlying == ticker).ExecuteDeleteAsync();
        await db.BacktestUnderlyingBars.Where(b => b.Underlying == ticker).ExecuteDeleteAsync();
        await db.BacktestDividends.Where(d => d.Underlying == ticker).ExecuteDeleteAsync();
        await db.BacktestDataLoads.Where(l => l.Underlying == ticker).ExecuteDeleteAsync();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
