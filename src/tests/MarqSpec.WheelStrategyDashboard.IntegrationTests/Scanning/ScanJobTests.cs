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
// The scheduled scan on a real, migrated Postgres of its own, with a clock that starts a second before a market-hours
// slot and then runs at real speed: at start-up the job closes a run a stopped process left running, and at the slot
// it scans again with the newest run's filter. Before any scan there is no filter, and nothing is scheduled.
[Trait("Deployment", "None")]
public sealed class ScanJobTests : IAsyncLifetime
{
    // Tuesday 2026-12-01, 10:29:50 in New York: the 10:30 slot comes ten seconds later, once the test has seeded its run.
    private static readonly DateTimeOffset BeforeSlot = new(2026, 12, 1, 15, 29, 50, TimeSpan.Zero);
    private static readonly DateTimeOffset Slot = new(2026, 12, 1, 15, 30, 0, TimeSpan.Zero);

    private readonly MigratedDatabaseFixture _database = new();
    private readonly RunningClock _clock = new(BeforeSlot);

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
        services.AddSingleton<IHostApplicationLifetime, Lifetime>();
        services.AddSingleton<ScanCoordinator>();
        return services.BuildServiceProvider();
    }

    private static ScanJob Job(ServiceProvider services) => new(
        services.GetRequiredService<ScanCoordinator>(),
        services.GetRequiredService<IServiceScopeFactory>(),
        Options.Create(new ScannerOptions { ScheduleEnabled = true, IntervalMinutes = 15 }),
        services.GetRequiredService<TimeProvider>(),
        NullLogger<ScanJob>.Instance);

    [Fact]
    public async Task Job_ShouldScanAgainWithTheNewestRunsFilter_AtTheNextSlot()
    {
        await using var services = Services();
        var newest = new ScanFilter { Version = ScanFilter.CurrentVersion, Cash = 222_000m, MaxSharePrice = 400m };
        long leftRunning;
        await using (var scope = services.CreateAsyncScope())
        {
            var scans = scope.ServiceProvider.GetRequiredService<ScanService>();
            leftRunning = (await scans.StartAsync(newest with { Cash = 1_000m }, ScanTrigger.OnDemand, CancellationToken.None)).Id;
            var run = await scans.StartAsync(newest, ScanTrigger.OnDemand, CancellationToken.None);
            await scans.RunAsync(run.Id, CancellationToken.None);
        }

        var job = Job(services);
        await job.StartAsync(CancellationToken.None);
        var scheduled = await UntilScheduledRunAsync(TimeSpan.FromSeconds(60), ended: true);
        await job.StopAsync(CancellationToken.None);

        scheduled.Should().NotBeNull("the 10:30 slot came seconds after the job started");
        await using var read = _database.NewContext();
        var stored = await read.ScanRuns.AsNoTracking().SingleAsync(r => r.Id == scheduled!.Id);
        ScanFilterDocument.Parse(stored.FilterJson).Filter.Should().Be(newest);
        stored.Status.Should().Be(RunStatus.Complete);
        stored.StartedAt.Should().BeOnOrAfter(Slot);
        (await read.ScanRuns.CountAsync(r => r.Trigger == ScanTrigger.Scheduled)).Should().Be(1, "the next slot is 15 minutes on");
        var closed = await read.ScanRuns.AsNoTracking().SingleAsync(r => r.Id == leftRunning);
        closed.Status.Should().Be(RunStatus.Failed, "the job closed at start-up the run a stopped process left running");
    }

    [Fact]
    public async Task Job_ShouldScheduleNothing_WhenNoScanHasRunYet()
    {
        await using var services = Services();
        var job = Job(services);

        await job.StartAsync(CancellationToken.None);
        var scheduled = await UntilScheduledRunAsync(TimeSpan.FromSeconds(15), ended: false);
        await job.StopAsync(CancellationToken.None);

        scheduled.Should().BeNull("with no run there is no filter to repeat, though the 10:30 slot passed");
        await using var read = _database.NewContext();
        (await read.ScanRuns.CountAsync()).Should().Be(0);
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
