using MarqSpec.WheelStrategyDashboard.Api.Scanner;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Scanning;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Scanning;

// reference: REQUIREMENTS.md FR-4;
// The coordinator the scanner routes and the scan job share, on a real, migrated Postgres: one scan at a time, and a
// scan that stops on an error the provider does not type is stored as failed rather than left running.
[Collection(MigratedDatabaseGroup.Name)]
[Trait("Deployment", "None")]
public sealed class ScanCoordinatorTests(MigratedDatabaseFixture database)
{
    private static readonly ScanFilter Filter = new() { Version = ScanFilter.CurrentVersion, Cash = 1_000_000m };

    private ServiceProvider Services(IMarketDataProvider market)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWheelData(_ => database.ConnectionString);
        services.AddSingleton(market);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(ScanOptions.Default with { RateLimitBackoff = TimeSpan.Zero, MaxBackoff = TimeSpan.Zero });
        services.AddScoped<ScanService>();
        services.AddSingleton<IHostApplicationLifetime, Lifetime>();
        services.AddSingleton<ScanCoordinator>();
        return services.BuildServiceProvider();
    }

    private static SyntheticMarketDataProvider Market() => new(Options.Create(new SyntheticMarketOptions()), TimeProvider.System);

    private static async Task<ScanRunView> ReadAsync(ServiceProvider services, long runId)
    {
        await using var scope = services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ScanService>().GetAsync(runId, CancellationToken.None))!;
    }

    [Fact]
    public async Task TryStart_ShouldRefuseASecondScan_WhileOneIsRunning()
    {
        var market = new HeldMarket(Market());
        await using var services = Services(market);
        var coordinator = services.GetRequiredService<ScanCoordinator>();

        var first = await coordinator.TryStartAsync(Filter, ScanTrigger.OnDemand, CancellationToken.None);
        await market.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var second = await coordinator.TryStartAsync(Filter, ScanTrigger.Scheduled, CancellationToken.None);
        var runningMeanwhile = coordinator.IsRunning;
        market.Release.SetResult();
        await coordinator.Current.WaitAsync(TimeSpan.FromMinutes(1));

        first.Should().NotBeNull();
        first!.Status.Should().Be(RunStatus.Running);
        second.Should().BeNull("a second scan is refused, not queued, while one runs");
        runningMeanwhile.Should().BeTrue();
        coordinator.IsRunning.Should().BeFalse();
        (await ReadAsync(services, first.Id)).Status.Should().Be(RunStatus.Complete);
        (await coordinator.TryStartAsync(Filter, ScanTrigger.OnDemand, CancellationToken.None)).Should().NotBeNull(
            "once a scan ends the next one may start");
        await coordinator.Current.WaitAsync(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Run_ShouldBeStoredAsFailed_WhenTheScanStopsOnAnErrorTheProviderDoesNotType()
    {
        await using var services = Services(new BrokenMarket(Market()));
        var coordinator = services.GetRequiredService<ScanCoordinator>();

        var started = await coordinator.TryStartAsync(Filter, ScanTrigger.OnDemand, CancellationToken.None);
        await coordinator.Current.WaitAsync(TimeSpan.FromMinutes(1));

        var stored = await ReadAsync(services, started!.Id);
        stored.Status.Should().Be(RunStatus.Failed);
        stored.StopReason.Should().Be("The scan stopped on an error in the API; the log names its type.");
        stored.CompletedAt.Should().NotBeNull();
        coordinator.IsRunning.Should().BeFalse("a failed scan frees the coordinator");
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

    /// <summary>Forwards every call, but holds the list of optionable tickers until <see cref="Release"/> is set.</summary>
    private class HeldMarket(IMarketDataProvider inner) : IMarketDataProvider
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public virtual async Task<IReadOnlyList<OptionableAsset>> GetOptionableAssetsAsync(CancellationToken cancellationToken)
        {
            Reached.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return await inner.GetOptionableAssetsAsync(cancellationToken);
        }

        public Task<StockQuote> GetLatestStockQuoteAsync(Ticker ticker, CancellationToken cancellationToken) =>
            inner.GetLatestStockQuoteAsync(ticker, cancellationToken);

        public Task<IReadOnlyList<DailyBar>> GetDailyBarsAsync(Ticker ticker, DateOnly firstDate, DateOnly lastDate,
            CancellationToken cancellationToken) => inner.GetDailyBarsAsync(ticker, firstDate, lastDate, cancellationToken);

        public Task<IReadOnlyList<OptionChainEntry>> GetOptionChainAsync(Ticker underlying, DateOnly expiry,
            CancellationToken cancellationToken) => inner.GetOptionChainAsync(underlying, expiry, cancellationToken);

        public Task<IReadOnlyList<OptionContract>> GetOptionContractsAsync(Ticker underlying, DateOnly firstExpiry,
            DateOnly lastExpiry, CancellationToken cancellationToken) =>
            inner.GetOptionContractsAsync(underlying, firstExpiry, lastExpiry, cancellationToken);

        public Task<IReadOnlyList<OptionBar>> GetOptionBarsAsync(OptionSymbol contract, DateOnly firstDate,
            DateOnly lastDate, CancellationToken cancellationToken) =>
            inner.GetOptionBarsAsync(contract, firstDate, lastDate, cancellationToken);

        public Task<IReadOnlyList<MarketSession>> GetMarketCalendarAsync(DateOnly firstDate, DateOnly lastDate,
            CancellationToken cancellationToken) => inner.GetMarketCalendarAsync(firstDate, lastDate, cancellationToken);

        public Task<CorporateActions> GetCorporateActionsAsync(Ticker ticker, DateOnly firstDate, DateOnly lastDate,
            CancellationToken cancellationToken) => inner.GetCorporateActionsAsync(ticker, firstDate, lastDate, cancellationToken);
    }

    /// <summary>Fails the list of optionable tickers with an exception that is not a <see cref="MarketDataException"/>.</summary>
    private sealed class BrokenMarket(IMarketDataProvider inner) : HeldMarket(inner)
    {
        public override Task<IReadOnlyList<OptionableAsset>> GetOptionableAssetsAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Synthetic fault.");
    }
}
