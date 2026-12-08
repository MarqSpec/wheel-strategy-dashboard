using MarqSpec.WheelStrategyDashboard.Api.Scanner;
using MarqSpec.WheelStrategyDashboard.Providers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Scanner;

// reference: REQUIREMENTS.md FR-4 (D-29);
public sealed class ScanCalendarTests : IDisposable
{
    // Tuesday 2026-12-01, 15:00 UTC: 10:00 in New York.
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 1);

    private readonly IMarketDataProvider _market = A.Fake<IMarketDataProvider>();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly ServiceProvider _services;

    public ScanCalendarTests()
    {
        _services = new ServiceCollection().AddSingleton(_market).BuildServiceProvider();
        A.CallTo(() => _market.GetMarketCalendarAsync(A<DateOnly>._, A<DateOnly>._, A<CancellationToken>._))
            .ReturnsLazily((DateOnly first, DateOnly _, CancellationToken _) =>
                Task.FromResult<IReadOnlyList<MarketSession>>([Session(first)]));
    }

    public void Dispose() => _services.Dispose();

    private ScanCalendar Calendar() =>
        new(_services.GetRequiredService<IServiceScopeFactory>(), _clock, NullLogger<ScanCalendar>.Instance);

    private static MarketSession Session(DateOnly day) =>
        new(day, new TimeOnly(9, 30), new TimeOnly(16, 0), new Provenance("synthetic", Freshness.Simulated, Now));

    [Fact]
    public async Task SessionsAsync_ShouldReadFromTodaysNewYorkDateForTwoWeeks_WhenFirstAsked()
    {
        using var calendar = Calendar();

        var sessions = await calendar.SessionsAsync(CancellationToken.None);

        sessions.Should().Equal(Session(Today));
        A.CallTo(() => _market.GetMarketCalendarAsync(Today, Today.AddDays(ScanCalendar.DaysAhead), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task SessionsAsync_ShouldReadNewYorksDate_WhenTheUtcDateIsAlreadyTomorrow()
    {
        // 02:00 UTC on 2 December is 21:00 on 1 December in New York.
        _clock.SetUtcNow(new DateTimeOffset(2026, 12, 2, 2, 0, 0, TimeSpan.Zero));
        using var calendar = Calendar();

        await calendar.SessionsAsync(CancellationToken.None);

        A.CallTo(() => _market.GetMarketCalendarAsync(Today, A<DateOnly>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task SessionsAsync_ShouldReadOnceADay_WhenAskedAgainTheSameDay()
    {
        using var calendar = Calendar();

        await calendar.SessionsAsync(CancellationToken.None);
        _clock.Advance(TimeSpan.FromHours(5));
        var again = await calendar.SessionsAsync(CancellationToken.None);

        again.Should().Equal(Session(Today));
        A.CallTo(() => _market.GetMarketCalendarAsync(A<DateOnly>._, A<DateOnly>._, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task SessionsAsync_ShouldReadAgain_WhenTheNewYorkDateHasChanged()
    {
        using var calendar = Calendar();

        await calendar.SessionsAsync(CancellationToken.None);
        _clock.Advance(TimeSpan.FromDays(1));
        var tomorrow = await calendar.SessionsAsync(CancellationToken.None);

        tomorrow.Should().Equal(Session(Today.AddDays(1)));
        A.CallTo(() => _market.GetMarketCalendarAsync(A<DateOnly>._, A<DateOnly>._, A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly();
    }

    [Fact]
    public async Task SessionsAsync_ShouldBeNullAndKeepNothing_WhenTheProviderCannotServeTheCalendar()
    {
        A.CallTo(() => _market.GetMarketCalendarAsync(A<DateOnly>._, A<DateOnly>._, A<CancellationToken>._))
            .Throws(new MarketDataException(MarketDataErrorKind.Unavailable, "Unavailable: synthetic outage.")).Once();
        using var calendar = Calendar();

        var failed = await calendar.SessionsAsync(CancellationToken.None);
        var retried = await calendar.SessionsAsync(CancellationToken.None);

        failed.Should().BeNull();
        retried.Should().Equal([Session(Today)], "a calendar that could not be read is read again on the next ask");
    }
}
