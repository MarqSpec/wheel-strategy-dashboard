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

// reference: REQUIREMENTS.md FR-13, D-21;
// The cache keeps one option bar per contract, session and feed, at whichever rate solved it last, so two loads of one
// ticker at different rates rewrite each other's bars. Each test holds one load part-way, at a provider call, while a
// load at another rate is started, then lets both finish and compares each one's read with a straight load of its own
// request: the second load waits for the first instead of rewriting the bars the first has checked and is about to
// read. The class has a database of its own.
[Trait("Deployment", "None")]
public sealed class BacktestCacheRaceTests(MigratedDatabaseFixture database) : IClassFixture<MigratedDatabaseFixture>
{
    // Wednesday 2026-07-01, 11:30 in New York.
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 15, 30, 0, TimeSpan.Zero);
    private static readonly BacktestDataSettings AtFour = new(StrikeBandPercent: 10m);
    private static readonly BacktestDataSettings AtEight = AtFour with { RiskFreeRate = 0.08m };
    private static readonly DateOnly January = new(2026, 1, 5);
    private static readonly DateOnly JanuaryEnd = new(2026, 1, 31);
    private static readonly DateOnly February = new(2026, 2, 1);
    private static readonly DateOnly FebruaryEnd = new(2026, 2, 28);

    private static RecordingMarket Market() =>
        new(new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions()), new FixedClock(Now)));

    private async Task<BacktestHistory> LoadAsync(string ticker, DateOnly from, DateOnly to, BacktestDataSettings settings,
        int maxDaysToExpiry, RecordingMarket? market = null)
    {
        await using var db = database.NewContext();
        var loader = new BacktestDataLoader(db, market ?? Market(), new FixedClock(Now), NullLogger<BacktestDataLoader>.Instance);
        var data = await loader.LoadAsync([ticker], from, to, maxDaysToExpiry, settings, CancellationToken.None);
        return data.Histories.Single();
    }

    // The order the review found: a load whose sessions are all covered is filling a contract carried across two loads
    // when a load of the same request at another rate solves every bar again. Without the ticker held, the
    // second load rewrote the bars the first had counted as loaded, and the first read back only the carried ones.
    [Fact]
    public async Task LoadAsync_ShouldReadWhatAStraightLoadWould_WhenALoadAtAnotherRateStartsWhileItFillsACarriedContract()
    {
        await ClearAsync("WHLX");
        await LoadAsync("WHLX", January, JanuaryEnd, AtFour, 30);
        await LoadAsync("WHLX", February, FebruaryEnd, AtFour, 60);
        var (held, reached, release) = HeldAtActions();

        var first = LoadAsync("WHLX", January, FebruaryEnd, AtFour, 30, held);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(60));
        var second = LoadAsync("WHLX", January, FebruaryEnd, AtEight, 30);
        var waited = await WaitedForTheTickerAsync(second);
        release.TrySetResult();
        var (atFour, atEight) = (await first, await second);

        await AssertSameAsAStraightLoadAsync("WHLX", atFour, January, FebruaryEnd, AtFour, 30);
        await AssertSameAsAStraightLoadAsync("WHLX", atEight, January, FebruaryEnd, AtEight, 30);
        waited.Should().BeTrue("the load at 8% waits until the load at 4% has read its result");
    }

    // A load with a gap is held at the provider while a load at another rate covers the same dates: the second waits,
    // then finds nothing at its rate and loads the range itself, so each reads what it would have read alone.
    [Fact]
    public async Task LoadAsync_ShouldReadWhatAStraightLoadWould_WhenTwoLoadsAtDifferentRatesStartTogether()
    {
        await ClearAsync("ACME");
        await LoadAsync("ACME", January, JanuaryEnd, AtFour, 30);
        var market = Market();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        market.BeforeDailyBars = cancellationToken =>
        {
            reached.TrySetResult();
            return release.Task.WaitAsync(cancellationToken);
        };

        var first = LoadAsync("ACME", January, FebruaryEnd, AtFour, 30, market);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(60));
        var second = LoadAsync("ACME", January, FebruaryEnd, AtEight, 30);
        var waited = await WaitedForTheTickerAsync(second);
        release.TrySetResult();
        var (atFour, atEight) = (await first, await second);

        await AssertSameAsAStraightLoadAsync("ACME", atFour, January, FebruaryEnd, AtFour, 30);
        await AssertSameAsAStraightLoadAsync("ACME", atEight, January, FebruaryEnd, AtEight, 30);
        waited.Should().BeTrue("the load at 8% waits until the load at 4% has read its result");
    }

    // A load that has read its result leaves the ticker free, and one of another ticker never waits for it.
    [Fact]
    public async Task LoadAsync_ShouldNotWait_WhenAnotherTickerIsHeld()
    {
        await ClearAsync("WHLX");
        await ClearAsync("GLBX");
        var (held, reached, release) = HeldAtDailyBars();
        var first = LoadAsync("WHLX", January, JanuaryEnd, AtFour, 30, held);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(60));

        var other = await LoadAsync("GLBX", January, JanuaryEnd, AtEight, 30).WaitAsync(TimeSpan.FromSeconds(60));

        other.Sessions.Should().NotBeEmpty();
        release.TrySetResult();
        (await first).Sessions.Should().NotBeEmpty();
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())",
            connection);
        ((long)(await command.ExecuteScalarAsync())!).Should().Be(0, "every load released the ticker it held");
    }

    private static (RecordingMarket Market, TaskCompletionSource Reached, TaskCompletionSource Release) HeldAtActions()
    {
        var market = Market();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        market.BeforeActions = cancellationToken =>
        {
            reached.TrySetResult();
            return release.Task.WaitAsync(cancellationToken);
        };
        return (market, reached, release);
    }

    private static (RecordingMarket Market, TaskCompletionSource Reached, TaskCompletionSource Release) HeldAtDailyBars()
    {
        var market = Market();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        market.BeforeDailyBars = cancellationToken =>
        {
            reached.TrySetResult();
            return release.Task.WaitAsync(cancellationToken);
        };
        return (market, reached, release);
    }

    // True once the load is waiting on an advisory lock in this class's database; false when it ended first, or had not
    // begun to wait after 30 seconds.
    private async Task<bool> WaitedForTheTickerAsync(Task load)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
        while (!load.IsCompleted && DateTimeOffset.UtcNow < deadline)
        {
            await using var command = new NpgsqlCommand(
                """
                SELECT EXISTS (SELECT 1 FROM pg_locks
                    WHERE locktype = 'advisory' AND NOT granted
                      AND database = (SELECT oid FROM pg_database WHERE datname = current_database()))
                """, connection);
            if ((bool)(await command.ExecuteScalarAsync())!)
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        return false;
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

    private async Task AssertSameAsAStraightLoadAsync(string ticker, BacktestHistory loaded, DateOnly from, DateOnly to,
        BacktestDataSettings settings, int maxDaysToExpiry)
    {
        await ClearAsync(ticker);
        var straight = await LoadAsync(ticker, from, to, settings, maxDaysToExpiry);

        loaded.OptionBars.Should().NotBeEmpty();
        Values(loaded).Should().BeEquivalentTo(Values(straight), o => o.WithStrictOrdering());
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
