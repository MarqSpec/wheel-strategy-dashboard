using System.Diagnostics;
using MarqSpec.WheelStrategyDashboard.Api.Scanner;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Scanning;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Scanning;

// reference: REQUIREMENTS.md FR-4 (D-5);
// The scheduled scan on a real, migrated Postgres of its own, with a clock that starts seconds before a slot of the
// synthetic calendar and then runs at real speed: at start-up the job closes a run a stopped process left running, and
// at the slot it scans with the pinned filter, whatever a scan on demand used since. With no filter pinned, while the
// schedule is paused, or on a market holiday, nothing is scheduled.
[Trait("Deployment", "None")]
public sealed class ScanJobTests : IAsyncLifetime
{
    // Tuesday 2026-12-01, 10:29:50 in New York: the 10:30 slot comes ten seconds later, once the test has seeded its run.
    private static readonly DateTimeOffset BeforeSlot = new(2026, 12, 1, 15, 29, 50, TimeSpan.Zero);
    private static readonly DateTimeOffset Slot = new(2026, 12, 1, 15, 30, 0, TimeSpan.Zero);

    // Friday 2026-12-25, 10:29:50 in New York: Christmas Day, which the synthetic calendar has no session for.
    private static readonly DateTimeOffset BeforeChristmasSlot = new(2026, 12, 25, 15, 29, 50, TimeSpan.Zero);

    private readonly MigratedDatabaseFixture _database = new();
    private RunningClock _clock = new(BeforeSlot);

    public Task InitializeAsync() => _database.InitializeAsync();

    public Task DisposeAsync() => _database.DisposeAsync();

    private ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWheelData(_ => _database.ConnectionString);
        services.AddSingleton<IMarketDataProvider>(new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions()), _clock));
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton(ScanOptions.Default with { RateLimitBackoff = TimeSpan.Zero, MaxBackoff = TimeSpan.Zero });
        services.AddScoped<ScanService>();
        services.AddScoped<ScanScheduleStore>();
        services.AddSingleton<IHostApplicationLifetime, Lifetime>();
        services.AddSingleton<ScanCoordinator>();
        services.AddSingleton<ScanCalendar>();
        return services.BuildServiceProvider();
    }

    private static ScanJob Job(ServiceProvider services) => new(
        services.GetRequiredService<ScanCoordinator>(),
        services.GetRequiredService<ScanCalendar>(),
        services.GetRequiredService<IServiceScopeFactory>(),
        Options.Create(new ScannerOptions { ScheduleEnabled = true, IntervalMinutes = 15 }),
        services.GetRequiredService<TimeProvider>(),
        NullLogger<ScanJob>.Instance);

    [Fact]
    public async Task Job_ShouldScanWithThePinnedFilter_AtTheNextSlot_WhenAScanOnDemandUsedAnother()
    {
        await using var services = Services();
        var pinned = new ScanFilter { Version = ScanFilter.CurrentVersion, Cash = 222_000m, MaxSharePrice = 400m };
        var onDemand = new ScanFilter { Version = ScanFilter.CurrentVersion, Cash = 9_000m };
        long leftRunning;
        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ScanScheduleStore>().PinAsync(pinned, CancellationToken.None);
            var scans = scope.ServiceProvider.GetRequiredService<ScanService>();
            leftRunning = (await scans.StartAsync(pinned with { Cash = 1_000m }, ScanTrigger.OnDemand, CancellationToken.None)).Id;
            var run = await scans.StartAsync(onDemand, ScanTrigger.OnDemand, CancellationToken.None);
            await scans.RunAsync(run.Id, CancellationToken.None);
        }

        var job = Job(services);
        await job.StartAsync(CancellationToken.None);
        var scheduled = await UntilScheduledRunAsync(TimeSpan.FromSeconds(60), ended: true);
        await job.StopAsync(CancellationToken.None);

        scheduled.Should().NotBeNull("the 10:30 slot came seconds after the job started");
        await using var read = _database.NewContext();
        var stored = await read.ScanRuns.AsNoTracking().SingleAsync(r => r.Id == scheduled!.Id);
        ScanFilterDocument.Parse(stored.FilterJson).Filter.Should().Be(pinned, "the newest run's filter is not the schedule's");
        stored.Status.Should().Be(RunStatus.Complete);
        stored.StartedAt.Should().BeOnOrAfter(Slot);
        (await read.ScanRuns.CountAsync(r => r.Trigger == ScanTrigger.Scheduled)).Should().Be(1, "the next slot is 15 minutes on");
        var closed = await read.ScanRuns.AsNoTracking().SingleAsync(r => r.Id == leftRunning);
        closed.Status.Should().Be(RunStatus.Failed, "the job closed at start-up the run a stopped process left running");
    }

    [Fact]
    public async Task Job_ShouldScheduleNothing_WhenNoFilterIsPinned()
    {
        await using var services = Services();
        await using (var scope = services.CreateAsyncScope())
        {
            var scans = scope.ServiceProvider.GetRequiredService<ScanService>();
            var run = await scans.StartAsync(new ScanFilter { Version = ScanFilter.CurrentVersion, Cash = 9_000m },
                ScanTrigger.OnDemand, CancellationToken.None);
            await scans.RunAsync(run.Id, CancellationToken.None);
        }

        var job = Job(services);
        await job.StartAsync(CancellationToken.None);
        var scheduled = await UntilScheduledRunAsync(TimeSpan.FromSeconds(15), ended: false);
        await job.StopAsync(CancellationToken.None);

        scheduled.Should().BeNull("a scan on demand pins nothing, so there is no filter to repeat, though the 10:30 slot passed");
    }

    [Fact]
    public async Task Job_ShouldScheduleNothing_WhenTheScheduleIsPaused()
    {
        await using var services = Services();
        await using (var scope = services.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ScanScheduleStore>();
            await store.PinAsync(new ScanFilter { Version = ScanFilter.CurrentVersion, Cash = 222_000m }, CancellationToken.None);
            await store.SetPausedAsync(true, CancellationToken.None);
        }

        var job = Job(services);
        await job.StartAsync(CancellationToken.None);
        var scheduled = await UntilScheduledRunAsync(TimeSpan.FromSeconds(15), ended: false);
        await job.StopAsync(CancellationToken.None);

        scheduled.Should().BeNull("the schedule is paused, though a filter is pinned and the 10:30 slot passed");
        await using var read = _database.NewContext();
        (await read.ScanRuns.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Job_ShouldStartNoScan_WhenTheSlotFallsOnAMarketHoliday()
    {
        _clock = new RunningClock(BeforeChristmasSlot);
        await using var services = Services();
        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ScanScheduleStore>()
                .PinAsync(new ScanFilter { Version = ScanFilter.CurrentVersion, Cash = 222_000m }, CancellationToken.None);
        }

        var job = Job(services);
        await job.StartAsync(CancellationToken.None);
        var scheduled = await UntilScheduledRunAsync(TimeSpan.FromSeconds(15), ended: false);
        await job.StopAsync(CancellationToken.None);

        scheduled.Should().BeNull("the 10:30 slot of Christmas Day passed, and the market has no session that day");
    }

    // The first scheduled run, once it exists (and, with ended, once it has stopped); null if none by the limit.
    private async Task<ScanRun?> UntilScheduledRunAsync(TimeSpan limit, bool ended)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < limit)
        {
            await using var db = _database.NewContext();
            if (await db.ScanRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Trigger == ScanTrigger.Scheduled) is { } run
                && (!ended || run.Status != RunStatus.Running))
            {
                return run;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }

        return null;
    }

    /// <summary>A clock that starts at a given instant and runs at real speed; its timers are real timers.</summary>
    private sealed class RunningClock(DateTimeOffset start) : TimeProvider
    {
        private readonly Stopwatch _since = Stopwatch.StartNew();

        public override DateTimeOffset GetUtcNow() => start + _since.Elapsed;
    }

    private sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication()
        {
        }
    }
}
