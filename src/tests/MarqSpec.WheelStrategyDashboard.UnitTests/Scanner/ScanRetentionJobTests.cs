using System.ComponentModel.DataAnnotations;
using System.Threading.Channels;
using MarqSpec.WheelStrategyDashboard.Api.Scanner;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Scanner;

// reference: REQUIREMENTS.md FR-5 (D-6), FR-10;
public sealed class ScanRetentionJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 7, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Cutoff_ShouldBeTheConfiguredDaysBeforeTheClock_WhenTheClockIsSet()
    {
        var clock = new FakeTimeProvider(Now);
        var options = new ScanRetentionOptions { CandidateDays = 730 };

        ScanRetentionJob.Cutoff(options, clock).Should().Be(Now - TimeSpan.FromDays(730));
    }

    // The days come from options: a hardcoded 730 would still pass the default and miss a one-day window.
    [Fact]
    public void Cutoff_ShouldBeOneDayBeforeTheClock_WhenTheDaysAreOne()
    {
        var clock = new FakeTimeProvider(Now);

        ScanRetentionJob.Cutoff(new ScanRetentionOptions { CandidateDays = 1 }, clock)
            .Should().Be(Now - TimeSpan.FromDays(1));
    }

    [Fact]
    public async Task PurgeOnceAsync_ShouldAskForThatCutoffAndBatch_WhenTheClockAndOptionsAreSet()
    {
        var clock = new FakeTimeProvider(Now);
        var retention = new ScanRetentionOptions { CandidateDays = 30 };
        DateTimeOffset? cutoff = null;
        var batch = 0;
        var purge = A.Fake<IScanRetentionPurge>();
        A.CallTo(() => purge.PurgeAsync(A<DateTimeOffset>._, A<int>._, A<CancellationToken>._))
            .ReturnsLazily((DateTimeOffset seen, int size, CancellationToken _) =>
            {
                cutoff = seen;
                batch = size;
                return Task.FromResult((0, 0));
            });
        var job = Job(purge, clock, retention, new ScanRetentionJobOptions { PurgeBatch = 7 });

        var deleted = await job.PurgeOnceAsync(CancellationToken.None);

        deleted.Should().Be((0, 0));
        cutoff.Should().Be(retention.CutoffFor(Now));
        batch.Should().Be(7);
    }

    // An empty store, and the same pass again: the job asks both times and stays on the clock's cutoff.
    [Fact]
    public async Task PurgeOnceAsync_ShouldAskAgainAndStayOnTheCutoff_WhenTheFirstPassDeletedNothing()
    {
        var clock = new FakeTimeProvider(Now);
        var seen = new List<DateTimeOffset>();
        var purge = A.Fake<IScanRetentionPurge>();
        A.CallTo(() => purge.PurgeAsync(A<DateTimeOffset>._, A<int>._, A<CancellationToken>._))
            .ReturnsLazily((DateTimeOffset cutoff, int _, CancellationToken _) =>
            {
                seen.Add(cutoff);
                return Task.FromResult((0, 0));
            });
        var job = Job(purge, clock, new ScanRetentionOptions { CandidateDays = 730 }, new ScanRetentionJobOptions());

        var expected = ScanRetentionJob.Cutoff(new ScanRetentionOptions { CandidateDays = 730 }, clock);

        (await job.PurgeOnceAsync(CancellationToken.None)).Should().Be((0, 0));
        (await job.PurgeOnceAsync(CancellationToken.None)).Should().Be((0, 0));

        seen.Should().Equal(expected, expected);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldPassTheSameCutoffAgain_WhenTheIntervalElapses()
    {
        var inner = new FakeTimeProvider(Now);
        var clock = new SignalingTimeProvider(inner);
        var seen = new List<DateTimeOffset>();
        var purge = A.Fake<IScanRetentionPurge>();
        A.CallTo(() => purge.PurgeAsync(A<DateTimeOffset>._, A<int>._, A<CancellationToken>._))
            .ReturnsLazily((DateTimeOffset cutoff, int _, CancellationToken _) =>
            {
                seen.Add(cutoff);
                return Task.FromResult((0, 0));
            });
        using var job = Job(purge, clock, new ScanRetentionOptions { CandidateDays = 10 }, new ScanRetentionJobOptions
        {
            PurgeIntervalHours = 24,
        });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await job.StartAsync(CancellationToken.None);
        await clock.Timers.Reader.ReadAsync(timeout.Token);
        clock.Delays[0].Should().Be(TimeSpan.FromHours(24));
        inner.Advance(TimeSpan.FromHours(24));
        await clock.Timers.Reader.ReadAsync(timeout.Token);
        await job.StopAsync(CancellationToken.None);

        seen.Should().HaveCount(2);
        seen[1].Should().Be(seen[0] + TimeSpan.FromHours(24));
        job.ExecuteTask!.IsFaulted.Should().BeFalse();
    }

    // A failed pass, including the one at start-up, waits 1 minute, then 2, 4, 8 and 15, and stays at 15.
    [Fact]
    public async Task ExecuteAsync_ShouldBackOffAndStayAtFifteenMinutes_WhenPassesKeepFailing()
    {
        var inner = new FakeTimeProvider(Now);
        var clock = new SignalingTimeProvider(inner);
        var purge = A.Fake<IScanRetentionPurge>();
        A.CallTo(() => purge.PurgeAsync(A<DateTimeOffset>._, A<int>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("not-a-connection-string"));
        using var job = Job(purge, clock, new ScanRetentionOptions(), new ScanRetentionJobOptions());
        TimeSpan[] expected =
        [
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(4),
            TimeSpan.FromMinutes(8),
            TimeSpan.FromMinutes(15),
            TimeSpan.FromMinutes(15),
        ];

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await job.StartAsync(CancellationToken.None);
        foreach (var delay in expected)
        {
            await clock.Timers.Reader.ReadAsync(timeout.Token);
            clock.Delays[^1].Should().Be(delay);
            inner.Advance(delay);
        }

        await job.StopAsync(CancellationToken.None);
        job.ExecuteTask!.IsFaulted.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnToTheInterval_WhenThePassAfterAFailureSucceeds()
    {
        var inner = new FakeTimeProvider(Now);
        var clock = new SignalingTimeProvider(inner);
        var calls = 0;
        var purge = A.Fake<IScanRetentionPurge>();
        A.CallTo(() => purge.PurgeAsync(A<DateTimeOffset>._, A<int>._, A<CancellationToken>._))
            .ReturnsLazily(() =>
            {
                calls++;
                if (calls == 1)
                {
                    throw new InvalidOperationException("not-a-connection-string");
                }

                return Task.FromResult((0, 0));
            });
        using var job = Job(purge, clock, new ScanRetentionOptions(), new ScanRetentionJobOptions { PurgeIntervalHours = 24 });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await job.StartAsync(CancellationToken.None);
        await clock.Timers.Reader.ReadAsync(timeout.Token);
        clock.Delays[0].Should().Be(TimeSpan.FromMinutes(1));
        inner.Advance(TimeSpan.FromMinutes(1));
        await clock.Timers.Reader.ReadAsync(timeout.Token);
        clock.Delays[1].Should().Be(TimeSpan.FromHours(24));
        await job.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldNotPurge_WhenTheJobIsOff()
    {
        var purge = A.Fake<IScanRetentionPurge>();
        using var job = Job(
            purge, new FakeTimeProvider(Now), new ScanRetentionOptions(), new ScanRetentionJobOptions { PurgeEnabled = false },
            new ThrowingScopes());

        await job.StartAsync(CancellationToken.None);
        await job.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        await job.StopAsync(CancellationToken.None);

        job.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
        A.CallTo(() => purge.PurgeAsync(A<DateTimeOffset>._, A<int>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    // The failure is logged by its type only: the message can carry a connection string, and the host stays up.
    [Fact]
    public async Task ExecuteAsync_ShouldLogTheExceptionTypeAndKeepRunning_WhenThePurgeThrows()
    {
        var inner = new FakeTimeProvider(Now);
        var clock = new SignalingTimeProvider(inner);
        var purge = A.Fake<IScanRetentionPurge>();
        A.CallTo(() => purge.PurgeAsync(A<DateTimeOffset>._, A<int>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("not-a-connection-string"));
        var log = new ListLogger<ScanRetentionJob>();
        using var job = Job(purge, clock, new ScanRetentionOptions(), new ScanRetentionJobOptions(), logger: log);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await job.StartAsync(CancellationToken.None);
        await clock.Timers.Reader.ReadAsync(timeout.Token);
        clock.Delays[0].Should().Be(ScanRetentionJob.RetryDelay(1));
        await job.StopAsync(CancellationToken.None);

        job.ExecuteTask!.IsFaulted.Should().BeFalse();
        log.Messages.Should().Contain(message => message.Contains("InvalidOperationException", StringComparison.Ordinal));
        string.Join('\n', log.Messages).Should().NotContain("not-a-connection-string");
    }

    [Fact]
    public async Task ExecuteAsync_ShouldLogTheCounts_WhenThePassDeletesRows()
    {
        var inner = new FakeTimeProvider(Now);
        var clock = new SignalingTimeProvider(inner);
        var purge = A.Fake<IScanRetentionPurge>();
        A.CallTo(() => purge.PurgeAsync(A<DateTimeOffset>._, A<int>._, A<CancellationToken>._))
            .Returns(Task.FromResult((4, 2)));
        var log = new ListLogger<ScanRetentionJob>();
        using var job = Job(purge, clock, new ScanRetentionOptions(), new ScanRetentionJobOptions(), logger: log);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await job.StartAsync(CancellationToken.None);
        await clock.Timers.Reader.ReadAsync(timeout.Token);
        await job.StopAsync(CancellationToken.None);

        log.Messages.Should().Contain("Scan retention: deleted 4 candidate(s) and 2 run(s).");
    }

    private static ScanRetentionJob Job(
        IScanRetentionPurge purge,
        TimeProvider clock,
        ScanRetentionOptions retention,
        ScanRetentionJobOptions schedule,
        IServiceScopeFactory? scopes = null,
        ILogger<ScanRetentionJob>? logger = null) => new(
        scopes ?? new PurgeScopes(purge),
        Options.Create(retention),
        Options.Create(schedule),
        clock,
        logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<ScanRetentionJob>.Instance);

    private sealed class PurgeScopes(IScanRetentionPurge purge) : IServiceScopeFactory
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
