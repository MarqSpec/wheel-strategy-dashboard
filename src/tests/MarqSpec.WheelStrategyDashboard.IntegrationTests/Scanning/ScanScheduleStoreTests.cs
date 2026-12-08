using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Scanning;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Scanning;

// reference: REQUIREMENTS.md FR-4 (D-29);
// The scheduled scan's pause and pinned filter on a real, migrated Postgres of its own: a pin and a pause each leave
// the other alone, a scan on demand changes neither, and the migration pins the filter the schedule repeated before.
[Trait("Deployment", "None")]
public sealed class ScanScheduleStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);
    private static readonly ScanFilter Pinned = new() { Version = ScanFilter.CurrentVersion, Cash = 30_000m, MaxSharePrice = 250m };
    private static readonly ScanFilter OnDemand = new() { Version = ScanFilter.CurrentVersion, Cash = 5_000m };

    private readonly MigratedDatabaseFixture _database = new();
    private readonly FakeTimeProvider _clock = new(Now);

    public Task InitializeAsync() => _database.InitializeAsync();

    public Task DisposeAsync() => _database.DisposeAsync();

    private ScanScheduleStore Store(WheelDbContext db) => new(db, _clock);

    [Fact]
    public async Task Read_ShouldBeOnWithNoFilter_WhenTheDatabaseIsNew()
    {
        await using var db = _database.NewContext();

        (await Store(db).ReadAsync(CancellationToken.None)).Should().Be(ScanScheduleSettings.Initial);
    }

    [Fact]
    public async Task Pin_ShouldKeepTheFilterAndWhenItWasPinned_WhenReadByANewContext()
    {
        await using (var db = _database.NewContext())
        {
            await Store(db).PinAsync(Pinned, CancellationToken.None);
        }

        await using var read = _database.NewContext();
        (await Store(read).ReadAsync(CancellationToken.None)).Should().Be(new ScanScheduleSettings(false, Pinned, Now));
    }

    [Fact]
    public async Task Pause_ShouldKeepThePinnedFilter_AndResumeShouldKeepItToo()
    {
        await using var db = _database.NewContext();
        var store = Store(db);
        await store.PinAsync(Pinned, CancellationToken.None);

        var paused = await store.SetPausedAsync(true, CancellationToken.None);
        _clock.Advance(TimeSpan.FromMinutes(5));
        var resumed = await store.SetPausedAsync(false, CancellationToken.None);

        paused.Should().Be(new ScanScheduleSettings(true, Pinned, Now));
        resumed.Should().Be(new ScanScheduleSettings(false, Pinned, Now), "a resume leaves the filter and its pin time alone");
    }

    [Fact]
    public async Task Pin_ShouldKeepThePause_WhenTheScheduleIsPaused()
    {
        await using var db = _database.NewContext();
        var store = Store(db);
        await store.SetPausedAsync(true, CancellationToken.None);

        var pinned = await store.PinAsync(Pinned, CancellationToken.None);

        pinned.Paused.Should().BeTrue("pinning a filter does not resume a paused schedule");
        pinned.Filter.Should().Be(Pinned);
    }

    [Fact]
    public async Task Pin_ShouldStayUnchanged_WhenAScanOnDemandRunsWithAnotherFilter()
    {
        await using (var db = _database.NewContext())
        {
            await Store(db).PinAsync(Pinned, CancellationToken.None);
        }

        await using (var db = _database.NewContext())
        {
            var market = new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions()), _clock);
            var scans = new ScanService(db, market, _clock, NullLogger<ScanService>.Instance,
                ScanOptions.Default with { RateLimitBackoff = TimeSpan.Zero, MaxBackoff = TimeSpan.Zero });
            var run = await scans.StartAsync(OnDemand, ScanTrigger.OnDemand, CancellationToken.None);
            await scans.RunAsync(run.Id, CancellationToken.None);
        }

        await using var read = _database.NewContext();
        (await Store(read).ReadAsync(CancellationToken.None)).Filter.Should().Be(Pinned);
    }

    [Fact]
    public async Task Pin_ShouldWriteTheRowAgain_WhenItIsMissing()
    {
        await using var db = _database.NewContext();
        await db.ScanScheduleStates.ExecuteDeleteAsync();
        var store = Store(db);

        (await store.ReadAsync(CancellationToken.None)).Should().Be(ScanScheduleSettings.Initial);
        await store.SetPausedAsync(true, CancellationToken.None);
        (await store.PinAsync(Pinned, CancellationToken.None)).Should().Be(new ScanScheduleSettings(true, Pinned, Now));
        (await db.ScanScheduleStates.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Table_ShouldRefuseASecondRow_WhenOneIsInsertedWithAnotherKey()
    {
        await using var db = _database.NewContext();
        db.ScanScheduleStates.Add(new ScanScheduleState { Id = 2, ChangedAt = Now });

        var act = () => db.SaveChangesAsync();

        await act.Should().ThrowAsync<DbUpdateException>("there is one schedule, so one row");
    }
}

// The migration that adds the schedule's row pins the newest run's filter, which the schedule repeated until then, so
// an upgrade does not change what the scheduled scan does (D-29).
[Trait("Deployment", "None")]
public sealed class ScanScheduleMigrationTests : IAsyncLifetime
{
    private const string Before = "20261207002327_RuleSetVersions";

    private readonly MigratedDatabaseFixture _database = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task Migrate_ShouldPinTheNewestRunsFilter_WhenRunsExistBeforeTheUpgrade()
    {
        var older = new ScanFilter { Version = ScanFilter.CurrentVersion, Cash = 1_000m };
        var newest = new ScanFilter { Version = ScanFilter.CurrentVersion, Cash = 42_000m, MinSharePrice = 10m };
        await using (var db = _database.NewContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(Before);
            var rules = Seed.RuleSet();
            db.ScanRuns.AddRange(
                Run(rules, Seed.Now, newest),
                Run(rules, Seed.Now.AddMinutes(-15), older));
            await db.SaveChangesAsync();
        }

        await using (var db = _database.NewContext())
        {
            await db.Database.MigrateAsync();
        }

        await using var read = _database.NewContext();
        var settings = await new ScanScheduleStore(read, TimeProvider.System).ReadAsync(CancellationToken.None);
        settings.Paused.Should().BeFalse();
        settings.Filter.Should().Be(newest);
        settings.FilterPinnedAt.Should().NotBeNull();
    }

    private static ScanRun Run(SavedRuleSet rules, DateTimeOffset startedAt, ScanFilter filter) => new()
    {
        StartedAt = startedAt,
        CompletedAt = startedAt.AddMinutes(2),
        Status = RunStatus.Complete,
        Trigger = ScanTrigger.OnDemand,
        CashBudget = filter.Cash,
        FilterJson = ScanFilterDocument.Serialize(filter),
        SavedRuleSet = rules,
    };
}
