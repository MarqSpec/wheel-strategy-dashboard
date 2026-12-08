using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using OptionRight = MarqSpec.WheelStrategyDashboard.Core.Wheel.OptionRight;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Backtest;

// reference: REQUIREMENTS.md FR-13, D-10;
// The backtest's market-data cache against a real, migrated Postgres and the synthetic market at a fixed clock: a range
// is read from the provider once and from the cache after; only the sessions no matching load covers are read again.
// Every test keeps to its own ticker, so others' rows do not reach it.
[Collection(MigratedDatabaseGroup.Name)]
[Trait("Deployment", "None")]
public sealed class BacktestDataLoaderTests(MigratedDatabaseFixture database)
{
    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 7, 1, 15, 30, 0, TimeSpan.Zero));
    private static readonly DateOnly From = new(2026, 3, 2);
    private static readonly DateOnly To = new(2026, 3, 13);
    private static readonly BacktestDataSettings Settings = new(StrikeBandPercent: 10m);

    private static RecordingMarket Market() => new(new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions()), Clock));

    private async Task<BacktestData> LoadAsync(IMarketDataProvider market, string ticker, DateOnly? from = null, DateOnly? to = null,
        BacktestDataSettings? settings = null, int maxDaysToExpiry = 30)
    {
        await using var db = database.NewContext();
        return await new BacktestDataLoader(db, market, Clock, NullLogger<BacktestDataLoader>.Instance)
            .LoadAsync([ticker], from ?? From, to ?? To, maxDaysToExpiry, settings ?? Settings, CancellationToken.None);
    }

    private static decimal Intrinsic(BacktestOptionBar bar) =>
        bar.Right == OptionRight.Put ? bar.Strike - bar.UnderlyingClose : bar.UnderlyingClose - bar.Strike;

    private async Task<List<BacktestOptionBar>> OptionBarsAsync(string ticker)
    {
        await using var db = database.NewContext();
        return await db.BacktestOptionBars.AsNoTracking().Where(b => b.Underlying == ticker).ToListAsync();
    }

    [Fact]
    public async Task LoadAsync_ShouldCacheTheSessionsAndEachOptionBarsGreeks_WhenTheRangeIsLoadedForTheFirstTime()
    {
        var data = await LoadAsync(Market(), "ACME");

        data.Tickers.Should().ContainSingle().Which.Should().Be(
            new BacktestTickerData("ACME", From, To, 10, data.Tickers[0].OptionBars, data.Tickers[0].UnknownBars, FromCache: false));
        data.Freshness.Should().Be(DataFreshness.Simulated);
        data.Assumptions.Should().Contain(a => a.StartsWith("No historical option quotes", StringComparison.Ordinal));

        var bars = (await OptionBarsAsync("ACME")).Where(b => !b.NoTrade).ToList();
        bars.Should().HaveCount(data.Tickers[0].OptionBars).And.NotBeEmpty();
        bars.Should().OnlyContain(b => b.Date >= From && b.Date <= To && b.Expiry >= b.Date && b.Expiry <= To.AddDays(30)
            && b.Close > 0m && b.UnderlyingClose > 0m);
        bars.Where(b => b.Expiry > b.Date && b.ImpliedVolatility == null).Should().OnlyContain(
            b => Math.Abs(b.Close - Intrinsic(b)) <= 0.05m,
            "a synthetic bar before expiry is a Black-Scholes price, so only one with no time value left to solve from has no IV");
        bars.Count(b => b.ImpliedVolatility != null).Should().BeGreaterThan(bars.Count * 9 / 10);
        bars.Where(b => b.Right == OptionRight.Put).Should().OnlyContain(b => b.Delta == null || (b.Delta >= -1m && b.Delta <= 0m));
        bars.Where(b => b.Right == OptionRight.Call).Should().OnlyContain(b => b.Delta == null || (b.Delta >= 0m && b.Delta <= 1m));
        bars.Where(b => b.ImpliedVolatility != null).Should().OnlyContain(b => b.ImpliedVolatility > 0.05m && b.ImpliedVolatility < 1.5m);
    }

    [Fact]
    public async Task LoadAsync_ShouldReadTheCacheAndCallNoProvider_WhenTheSameRangeIsLoadedAgain()
    {
        var first = await LoadAsync(Market(), "GLBX");
        var market = Market();

        var second = await LoadAsync(market, "GLBX");

        market.Calls.Should().BeEmpty();
        second.Tickers.Single().Should().Be(first.Tickers.Single() with { FromCache = true });
    }

    [Fact]
    public async Task LoadAsync_ShouldReadOnlyTheMissingSessions_WhenTheRangeRunsPastWhatIsCached()
    {
        await LoadAsync(Market(), "INIT");
        var inside = Market();
        await LoadAsync(inside, "INIT", new DateOnly(2026, 3, 4), new DateOnly(2026, 3, 10));
        var wider = Market();

        var data = await LoadAsync(wider, "INIT", From, new DateOnly(2026, 3, 20));

        inside.Calls.Should().BeEmpty();
        wider.Calls.Where(c => c.StartsWith("bars ", StringComparison.Ordinal)).Should().Equal("bars INIT 2026-03-14 2026-03-20");
        data.Tickers.Single().Should().Match<BacktestTickerData>(t => t.Sessions == 15 && t.DataTo == new DateOnly(2026, 3, 20) && !t.FromCache);
    }

    [Fact]
    public async Task LoadAsync_ShouldSolveTheBarsAgain_WhenTheRiskFreeRateChanges()
    {
        await LoadAsync(Market(), "STRK");
        var before = (await OptionBarsAsync("STRK")).ToDictionary(b => b.Id);
        var market = Market();

        var data = await LoadAsync(market, "STRK", settings: Settings with { RiskFreeRate = 0.08m });

        market.Calls.Should().NotBeEmpty();
        data.Tickers.Single().FromCache.Should().BeFalse();
        var after = await OptionBarsAsync("STRK");
        after.Select(b => b.Id).Should().BeEquivalentTo(before.Keys, "the same bars are solved again in place");
        after.Should().OnlyContain(b => b.RiskFreeRate == 0.08m);
        after.Where(b => b.ImpliedVolatility != null && before[b.Id].ImpliedVolatility != null)
            .Should().NotBeEmpty().And.OnlyContain(b => b.ImpliedVolatility != before[b.Id].ImpliedVolatility, "a higher rate gives other IVs");
        await using var db = database.NewContext();
        (await db.BacktestDataLoads.Where(l => l.Underlying == "STRK").Select(l => l.RiskFreeRate).ToListAsync())
            .Should().Equal(0.08m);
    }

    [Fact]
    public async Task LoadAsync_ShouldStoreTheGreeksAsUnknown_WhenABarHasNoTradesOrNoVolatilityPricesIt()
    {
        var market = Market();
        market.ReshapeOptionBars = bars => [.. bars.Select((bar, i) => (i % 3) switch
        {
            0 => bar with { TradeCount = 0 },
            1 => bar with { Close = bar.Close + 10_000m }, // worth more than any volatility makes it
            _ => bar,
        })];

        var data = await LoadAsync(market, "TYRL");

        var bars = (await OptionBarsAsync("TYRL")).Where(b => !b.NoTrade).ToList();
        bars.Where(b => b.TradeCount == 0 || b.Close > 10_000m).Should().NotBeEmpty()
            .And.OnlyContain(b => b.ImpliedVolatility == null && b.Delta == null, "unknown, never zero or the last value");
        data.Tickers.Single().UnknownBars.Should().BeGreaterThanOrEqualTo(bars.Count(b => b.TradeCount == 0 || b.Close > 10_000m));
    }

    [Fact]
    public async Task LoadAsync_ShouldLeaveTheRangeUnloaded_WhenTheProviderFailsPartWay()
    {
        var failing = Market();
        failing.FailOptionBarsAfter = 3;

        var act = () => LoadAsync(failing, "UMBR");

        await act.Should().ThrowAsync<MarketDataException>();
        await using (var db = database.NewContext())
        {
            (await db.BacktestDataLoads.AnyAsync(l => l.Underlying == "UMBR")).Should().BeFalse();
            (await db.BacktestOptionBars.AnyAsync(l => l.Underlying == "UMBR")).Should().BeFalse();
        }

        var retry = Market();
        var data = await LoadAsync(retry, "UMBR");
        retry.Calls.Should().NotBeEmpty();
        data.Tickers.Single().OptionBars.Should().BePositive();
    }

    [Fact]
    public async Task LoadAsync_ShouldThrowArgumentException_WhenTheFeedIsLongerThanItsColumn()
    {
        var act = () => LoadAsync(Market(), "WAYN", settings: Settings with { Feed = new string('x', 33) });

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task LoadAsync_ShouldThrowArgumentException_WhenTheRangeIsReversed()
    {
        var act = () => LoadAsync(Market(), "WAYN", To, From);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
