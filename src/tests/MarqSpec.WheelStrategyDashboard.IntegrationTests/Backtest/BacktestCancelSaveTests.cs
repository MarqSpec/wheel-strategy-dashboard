using MarqSpec.WheelStrategyDashboard.Api.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Backtest;

// reference: REQUIREMENTS.md FR-15;
// A cancel and the save that stores how a run ended, on a real, migrated Postgres, with that save held where each test
// lands its cancel. For the result, a provider failure and an unexpected error alike, a cancel inside the save, as its
// SQL runs, or before the save begins is refused (Saving) and the run ends as stored, complete or failed; the second
// pins the mark before the save starts: moved into it, that cancel would be accepted while the run ends otherwise. A
// cancel while the run still loads is accepted and the run is stored cancelled, even when the load then fails. A run
// that refused a cancel still ends failed when the API stops while its save fails. Each
// test runs its own ticker, or one no other run here caches, on a database of its own, so every run loads.
[Trait("Deployment", "None")]
public sealed class BacktestCancelSaveTests(MigratedDatabaseFixture database) : IClassFixture<MigratedDatabaseFixture>
{
    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 7, 1, 15, 30, 0, TimeSpan.Zero));
    private static readonly TimeSpan Wait = TimeSpan.FromMinutes(2);

    private static BacktestRequest Request(string ticker) =>
        new([ticker], new DateOnly(2026, 1, 5), new DateOnly(2026, 3, 31), 1_000_000m);

    private static RecordingMarket Market() =>
        new(new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions()), Clock));

    private ServiceProvider Services(IMarketDataProvider market, FinalSaveHold? hold = null, Lifetime? lifetime = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<WheelDbContext>(options =>
        {
            options.UseWheelPostgres(database.ConnectionString);
            if (hold is not null)
            {
                options.AddInterceptors(hold.Interceptors());
            }
        });
        services.AddSingleton(market);
        services.AddSingleton(Clock);
        services.AddSingleton(new BacktestDataSettings(StrikeBandPercent: 10m));
        services.AddScoped<BacktestDataLoader>();
        services.AddScoped<BacktestService>();
        if (lifetime is null)
        {
            services.AddSingleton<IHostApplicationLifetime, Lifetime>();
        }
        else
        {
            services.AddSingleton<IHostApplicationLifetime>(lifetime);
        }

        services.AddSingleton<BacktestCoordinator>();
        return services.BuildServiceProvider();
    }

    private async Task<BacktestRun> StoredAsync(long runId)
    {
        await using var db = database.NewContext();
        return await db.BacktestRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
    }

    [Theory]
    [InlineData(false, "INIT")]
    [InlineData(true, "STRK")]
    public async Task TryCancel_ShouldBeRefused_AndTheRunStoredComplete_OnceTheFinalSaveHasStarted(bool beforeSave, string ticker)
    {
        var hold = new FinalSaveHold(beforeSave ? HoldAt.BeforeSave : HoldAt.InsideSave, RunStatus.Complete);
        await using var services = Services(Market(), hold);
        var coordinator = services.GetRequiredService<BacktestCoordinator>();

        var started = await coordinator.TryStartAsync(Request(ticker), CancellationToken.None);
        await hold.Reached.Task.WaitAsync(Wait);
        var outcome = coordinator.TryCancel(started!.Summary.Id);
        var runningMeanwhile = (await StoredAsync(started.Summary.Id)).Status;
        hold.Release.SetResult();
        await coordinator.Current.WaitAsync(Wait);

        outcome.Should().Be(CancelOutcome.Saving, beforeSave
            ? "the run marks itself saving before its final save begins, so a cancel there is refused, not accepted and ignored"
            : "a cancel that lands while the final save runs is refused, not accepted and ignored");
        runningMeanwhile.Should().Be(RunStatus.Running, "until the save commits the run is stored running");
        var stored = await StoredAsync(started.Summary.Id);
        stored.Status.Should().Be(RunStatus.Complete, "a refused cancel leaves the run to end as its save stores it");
        stored.StopReason.Should().BeNull();
        coordinator.TryCancel(started.Summary.Id).Should().Be(CancelOutcome.NotRunning, "the ended run is no longer the one running");
    }

    [Fact]
    public async Task TryCancel_ShouldBeAccepted_AndTheRunStoredCancelled_BeforeTheFinalSaveStarts()
    {
        var market = Market();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        market.BeforeDailyBars = async cancellationToken =>
        {
            reached.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
        };
        var hold = new FinalSaveHold(HoldAt.BeforeSave, RunStatus.Complete);
        await using var services = Services(market, hold);
        var coordinator = services.GetRequiredService<BacktestCoordinator>();

        var started = await coordinator.TryStartAsync(Request("TYRL"), CancellationToken.None);
        await reached.Task.WaitAsync(Wait);
        var outcome = coordinator.TryCancel(started!.Summary.Id);
        await coordinator.Current.WaitAsync(Wait);
        release.TrySetResult();

        outcome.Should().Be(CancelOutcome.Accepted);
        var stored = await StoredAsync(started.Summary.Id);
        stored.Status.Should().Be(RunStatus.Cancelled, "a 202 always ends cancelled");
        stored.StopReason.Should().Be("The run was cancelled before it finished.");
        hold.Reached.Task.IsCompleted.Should().BeFalse("a run the cancel stopped never starts its final save");
    }

    [Theory]
    [InlineData(Failure.Provider, false, "ACME")]
    [InlineData(Failure.Provider, true, "GLBX")]
    [InlineData(Failure.Unexpected, false, "UMBR")]
    [InlineData(Failure.Unexpected, true, "WAYN")]
    public async Task TryCancel_ShouldBeRefused_AndTheRunStoredFailed_OnceItHasStartedToStoreAFailure(Failure failure,
        bool beforeSave, string ticker)
    {
        var market = Market();
        if (failure == Failure.Provider)
        {
            market.FailOptionBarsAfter = 0;
        }
        else
        {
            market.BeforeOptionBars = _ => throw new InvalidOperationException("Synthetic: an error the provider does not type.");
        }

        var hold = new FinalSaveHold(beforeSave ? HoldAt.BeforeSave : HoldAt.InsideSave, RunStatus.Failed);
        await using var services = Services(market, hold);
        var coordinator = services.GetRequiredService<BacktestCoordinator>();

        var started = await coordinator.TryStartAsync(Request(ticker), CancellationToken.None);
        await hold.Reached.Task.WaitAsync(Wait);
        var outcome = coordinator.TryCancel(started!.Summary.Id);
        var runningMeanwhile = (await StoredAsync(started.Summary.Id)).Status;
        hold.Release.SetResult();
        await coordinator.Current.WaitAsync(Wait);

        outcome.Should().Be(CancelOutcome.Saving, beforeSave
            ? "the run marks itself finishing before it stores a failure, so a cancel there is refused, not accepted and lost"
            : "a cancel that lands while the failure is stored is refused, not accepted and lost");
        runningMeanwhile.Should().Be(RunStatus.Running);
        var stored = await StoredAsync(started.Summary.Id);
        stored.Status.Should().Be(RunStatus.Failed, "a refused cancel leaves the run to end as the failure stores it");
        stored.StopReason.Should().Be(failure == Failure.Provider
            ? "The provider could not be reached; the run stopped before it finished."
            : "The run stopped on an error in the API; the log names its type.");
    }

    [Theory]
    [InlineData(Failure.Provider)]
    [InlineData(Failure.Unexpected)]
    public async Task TryCancel_ShouldBeAccepted_AndTheRunStoredCancelled_WhenTheLoadFailsAfterIt(Failure failure)
    {
        var market = Market();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        market.BeforeDailyBars = async _ =>
        {
            reached.TrySetResult();
            // The cancel is accepted while this waits; the failure that follows must not undo it.
            await release.Task.WaitAsync(Wait, CancellationToken.None);
            throw failure == Failure.Provider
                ? new MarketDataException(MarketDataErrorKind.Unavailable, "Unavailable: synthetic failure.")
                : new InvalidOperationException("Synthetic: an error the provider does not type.");
        };
        await using var services = Services(market, new FinalSaveHold(HoldAt.BeforeSave, RunStatus.Failed));
        var coordinator = services.GetRequiredService<BacktestCoordinator>();

        var started = await coordinator.TryStartAsync(Request("WHLX"), CancellationToken.None);
        await reached.Task.WaitAsync(Wait);
        var outcome = coordinator.TryCancel(started!.Summary.Id);
        release.SetResult();
        await coordinator.Current.WaitAsync(Wait);

        outcome.Should().Be(CancelOutcome.Accepted);
        var stored = await StoredAsync(started.Summary.Id);
        stored.Status.Should().Be(RunStatus.Cancelled, "a cancel accepted before the failure still ends cancelled: a 202 always does");
        stored.StopReason.Should().Be(BacktestService.CancelledReason);
    }

    [Fact]
    public async Task Shutdown_ShouldLeaveARunThatRefusedACancel_ToEndFailed_WhenItsSaveThenFails()
    {
        var hold = new FinalSaveHold(HoldAt.BeforeSave, RunStatus.Complete)
        {
            FailWith = new InvalidOperationException("Synthetic: the save fails after a cancel was refused."),
        };
        using var lifetime = new Lifetime();
        await using var services = Services(Market(), hold, lifetime);
        var coordinator = services.GetRequiredService<BacktestCoordinator>();

        var started = await coordinator.TryStartAsync(Request("SHUT"), CancellationToken.None);
        await hold.Reached.Task.WaitAsync(Wait);
        var outcome = coordinator.TryCancel(started!.Summary.Id);
        lifetime.StopApplication();
        hold.Release.SetResult();
        await coordinator.Current.WaitAsync(Wait);

        outcome.Should().Be(CancelOutcome.Saving);
        var stored = await StoredAsync(started.Summary.Id);
        stored.Status.Should().Be(RunStatus.Failed,
            "a run already marked saving ends as stored, here failed, even when the API stops while it saves");
        stored.StopReason.Should().Be("The run stopped on an error in the API; the log names its type.");
    }

    [Fact]
    public async Task TryCancel_ShouldAnswerNotRunning_ForARunThatIsNotTheOneRunning()
    {
        await using var services = Services(Market());
        var coordinator = services.GetRequiredService<BacktestCoordinator>();

        coordinator.TryCancel(987_654_321).Should().Be(CancelOutcome.NotRunning);
    }

    /// <summary>How the run fails.</summary>
    public enum Failure
    {
        /// <summary>The provider fails with a typed error, which the run stores itself.</summary>
        Provider,

        /// <summary>An error the provider does not type, which the coordinator stores.</summary>
        Unexpected,
    }

    /// <summary>The host's lifetime, whose stopping a test can signal, as a shutdown does.</summary>
    private sealed class Lifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _stopping = new();

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => _stopping.Token;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => _stopping.Cancel();

        public void Dispose() => _stopping.Dispose();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
