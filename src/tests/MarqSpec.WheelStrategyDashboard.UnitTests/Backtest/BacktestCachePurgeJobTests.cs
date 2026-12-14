using System.ComponentModel.DataAnnotations;
using System.Threading.Channels;
using MarqSpec.WheelStrategyDashboard.Api.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Backtest;

// reference: REQUIREMENTS.md FR-13.2, D-21;
// The purge job against a fake purge and an injected clock: the cutoff it asks for, when it runs, and that it stays
// off when told to.
public sealed class BacktestCachePurgeJobTests
{
    // 15:30 UTC on 1 July 2026 is 11:30 in New York, the same date.
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 15, 30, 0, TimeSpan.Zero);

    [Fact]
    public void Cutoff_ShouldBeTheSessionExactlyThreeYearsBack_WhenTheWindowIsTheDefault()
    {
        BacktestCachePurgeJob.Cutoff(new BacktestDataOptions(), new FakeTimeProvider(Now))
            .Should().Be(new DateOnly(2023, 7, 1));
    }

    // 02:00 UTC on 2 July is still 1 July in New York, so the cutoff does not move a day early.
    [Fact]
    public void Cutoff_ShouldFollowTheNewYorkDate_WhenUtcHasAlreadyTurnedTheDay()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 7, 2, 2, 0, 0, TimeSpan.Zero));

        BacktestCachePurgeJob.Cutoff(new BacktestDataOptions(), clock).Should().Be(new DateOnly(2023, 7, 1));
    }

    // The years come from options: a hardcoded 3 would pass the default and miss a one-year window.
    [Fact]
    public void Cutoff_ShouldBeOneYearBack_WhenTheWindowIsOneYear()
    {
        BacktestCachePurgeJob.Cutoff(new BacktestDataOptions { RetentionYears = 1 }, new FakeTimeProvider(Now))
            .Should().Be(new DateOnly(2025, 7, 1));
    }

    [Fact]
    public async Task PurgeOnceAsync_ShouldAskForTheClocksCutoff_WhenTheClockIsSet()
    {
        var seen = new List<DateOnly>();
        var job = Job(Recording(seen), new FakeTimeProvider(Now), new BacktestCacheJobOptions());

        var (cutoff, tickers) = await job.PurgeOnceAsync(CancellationToken.None);

        cutoff.Should().Be(new DateOnly(2023, 7, 1));
        tickers.Should().Be(2);
        seen.Should().Equal(new DateOnly(2023, 7, 1));
    }

    [Fact]
    public async Task ExecuteAsync_ShouldNotPurge_WhenTheJobIsOff()
    {
        var purge = A.Fake<IBacktestCachePurge>();
        using var job = Job(purge, new FakeTimeProvider(Now), new BacktestCacheJobOptions { PurgeEnabled = false },
            new ThrowingScopes());

        await job.StartAsync(CancellationToken.None);
        await job.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        await job.StopAsync(CancellationToken.None);

        job.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
        A.CallTo(() => purge.PurgeOlderThanAsync(A<DateOnly>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    // One pass at start-up, then one each interval, each with the cutoff of the clock's date at that pass.
    [Fact]
    public async Task ExecuteAsync_ShouldPurgeAgainWithTheNextDaysCutoff_WhenTheIntervalElapses()
    {
        var inner = new FakeTimeProvider(Now);
        var clock = new SignalingTimeProvider(inner);
        var seen = new List<DateOnly>();
        using var job = Job(Recording(seen), clock, new BacktestCacheJobOptions { PurgeIntervalHours = 24 });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await job.StartAsync(CancellationToken.None);
        await clock.Timers.Reader.ReadAsync(timeout.Token);
        clock.Delays[0].Should().Be(TimeSpan.FromHours(24));
        inner.Advance(TimeSpan.FromHours(24));
        await clock.Timers.Reader.ReadAsync(timeout.Token);
        await job.StopAsync(CancellationToken.None);

        seen.Should().Equal(new DateOnly(2023, 7, 1), new DateOnly(2023, 7, 2));
        job.ExecuteTask!.IsFaulted.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_ShouldWaitTheConfiguredHours_WhenTheIntervalIsNotTheDefault()
    {
        var clock = new SignalingTimeProvider(new FakeTimeProvider(Now));
        using var job = Job(Recording([]), clock, new BacktestCacheJobOptions { PurgeIntervalHours = 6 });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await job.StartAsync(CancellationToken.None);
        await clock.Timers.Reader.ReadAsync(timeout.Token);
        await job.StopAsync(CancellationToken.None);

        clock.Delays[0].Should().Be(TimeSpan.FromHours(6));
    }

    // The failure is logged by its type only, since the message can carry a connection string, and the next pass
    // comes after a minute, not the interval.
    [Fact]
    public async Task ExecuteAsync_ShouldLogTheTypeAndRetryAfterAMinute_WhenThePurgeThrows()
    {
        var inner = new FakeTimeProvider(Now);
        var clock = new SignalingTimeProvider(inner);
        var calls = 0;
        var purge = A.Fake<IBacktestCachePurge>();
        A.CallTo(() => purge.PurgeOlderThanAsync(A<DateOnly>._, A<CancellationToken>._))
            .ReturnsLazily(() =>
            {
                calls++;
                if (calls == 1)
                {
                    throw new InvalidOperationException("not-a-connection-string");
                }

                return Task.FromResult(0);
            });
        var log = new ListLogger<BacktestCachePurgeJob>();
        using var job = Job(purge, clock, new BacktestCacheJobOptions { PurgeIntervalHours = 24 }, logger: log);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await job.StartAsync(CancellationToken.None);
        await clock.Timers.Reader.ReadAsync(timeout.Token);
        clock.Delays[0].Should().Be(TimeSpan.FromMinutes(1));
        inner.Advance(TimeSpan.FromMinutes(1));
        await clock.Timers.Reader.ReadAsync(timeout.Token);
        clock.Delays[1].Should().Be(TimeSpan.FromHours(24));
        await job.StopAsync(CancellationToken.None);

        job.ExecuteTask!.IsFaulted.Should().BeFalse();
        log.Messages.Should().Contain(message => message.Contains("InvalidOperationException", StringComparison.Ordinal));
        string.Join('\n', log.Messages).Should().NotContain("not-a-connection-string");
    }

    [Fact]
    public void Defaults_ShouldPurgeOnceADayAndKeepThreeYears_WhenNotConfigured()
    {
        var schedule = new BacktestCacheJobOptions();

        schedule.PurgeEnabled.Should().BeTrue();
        schedule.PurgeIntervalHours.Should().Be(24);
        new BacktestDataOptions().RetentionYears.Should().Be(3);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(24)]
    [InlineData(168)]
    public void Validate_ShouldAcceptTheInterval_WhenItIsInRange(int hours)
    {
        Errors(new BacktestCacheJobOptions { PurgeIntervalHours = hours }).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(169)]
    public void Validate_ShouldRefuseTheInterval_WhenItIsOutOfRange(int hours)
    {
        Errors(new BacktestCacheJobOptions { PurgeIntervalHours = hours })
            .Should().ContainSingle(e => e.MemberNames.Contains(nameof(BacktestCacheJobOptions.PurgeIntervalHours)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(10)]
    public void Validate_ShouldAcceptTheYears_WhenTheyAreInRange(int years)
    {
        Errors(new BacktestDataOptions { RetentionYears = years }).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void Validate_ShouldRefuseTheYears_WhenTheyAreOutOfRange(int years)
    {
        Errors(new BacktestDataOptions { RetentionYears = years })
            .Should().ContainSingle(e => e.MemberNames.Contains(nameof(BacktestDataOptions.RetentionYears)));
    }

    // The composition in Program.cs: the job is a hosted service, and each scope's purge is that scope's loader.
    [Fact]
    public void Host_ShouldRegisterThePurgeJobAndTheScopedLoaderAsThePurge_WhenTheApiStarts()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ApiKeys:Keys:0:Name", "owner");
            builder.UseSetting("ApiKeys:Keys:0:Key", SyntheticKeys.Of("owner-key", "abcdef012"));
            builder.UseSetting("ApiKeys:Keys:0:Group", "Owner");
            builder.UseSetting("Database:ConnectionString", "Host=127.0.0.1;Port=1;Database=none;Username=none;Timeout=1");
            builder.UseSetting("ScanRetention:PurgeEnabled", "false");
            builder.UseSetting("Backtest:PurgeEnabled", "false");
            builder.UseSetting("Scanner:ScheduleEnabled", "false");
            builder.UseSetting("History:ReadEnabled", "false");
        });

        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IBacktestCachePurge>()
            .Should().BeSameAs(scope.ServiceProvider.GetRequiredService<BacktestDataLoader>());
        factory.Services.GetServices<IHostedService>().Should().ContainSingle(service => service is BacktestCachePurgeJob);
    }

    private static List<ValidationResult> Errors(object options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);
        return results;
    }

    private static IBacktestCachePurge Recording(List<DateOnly> seen)
    {
        var purge = A.Fake<IBacktestCachePurge>();
        A.CallTo(() => purge.PurgeOlderThanAsync(A<DateOnly>._, A<CancellationToken>._))
            .ReturnsLazily((DateOnly cutoff, CancellationToken _) =>
            {
                seen.Add(cutoff);
                return Task.FromResult(2);
            });
        return purge;
    }

    private static BacktestCachePurgeJob Job(
        IBacktestCachePurge purge,
        TimeProvider clock,
        BacktestCacheJobOptions schedule,
        IServiceScopeFactory? scopes = null,
        ILogger<BacktestCachePurgeJob>? logger = null) => new(
        scopes ?? new PurgeScopes(purge),
        Options.Create(new BacktestDataOptions()),
        Options.Create(schedule),
        clock,
        logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<BacktestCachePurgeJob>.Instance);

    private sealed class PurgeScopes(IBacktestCachePurge purge) : IServiceScopeFactory
    {
        private readonly ServiceProvider _provider = new ServiceCollection().AddSingleton(purge).BuildServiceProvider();

        public IServiceScope CreateScope() => _provider.CreateScope();
    }

    private sealed class ThrowingScopes : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new InvalidOperationException("the purge should not run");
    }

    private sealed class SignalingTimeProvider(FakeTimeProvider inner) : TimeProvider
    {
        public Channel<int> Timers { get; } = Channel.CreateUnbounded<int>();

        public List<TimeSpan> Delays { get; } = [];

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

        public override long GetTimestamp() => inner.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Add(dueTime);
            var timer = inner.CreateTimer(callback, state, dueTime, period);
            Timers.Writer.TryWrite(1);
            return timer;
        }
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }
}
