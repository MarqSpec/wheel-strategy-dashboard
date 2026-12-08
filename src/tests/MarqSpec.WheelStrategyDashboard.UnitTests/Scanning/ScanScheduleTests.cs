using MarqSpec.WheelStrategyDashboard.Core.Scanning;
using MarqSpec.WheelStrategyDashboard.Providers;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Scanning;

// reference: REQUIREMENTS.md FR-4 (D-5, D-29: every 15 minutes in the provider's sessions);
public class ScanScheduleTests
{
    private static readonly TimeSpan Fifteen = TimeSpan.FromMinutes(15);
    private static readonly TimeOnly Open = new(9, 30);
    private static readonly TimeOnly Close = new(16, 0);
    private static readonly TimeOnly EarlyClose = new(13, 0);
    private static readonly Provenance Read = new("calendar", Freshness.Live, new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));

    // 2026-12-01 is a Tuesday; New York is on EST (UTC-5) then.
    private static DateTimeOffset On(int month, int day, int hour, int minute, int second = 0) =>
        new(2026, month, day, hour, minute, second, TimeSpan.FromHours(-5));

    private static DateTimeOffset NewYork(int day, int hour, int minute, int second = 0) => On(12, day, hour, minute, second);

    // Every weekday from `first` to `last` as a full session, as a calendar with no holiday lists it.
    private static List<MarketSession> Weekdays(DateOnly first, DateOnly last)
    {
        var sessions = new List<MarketSession>();
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                sessions.Add(new MarketSession(day, Open, Close, Read));
            }
        }

        return sessions;
    }

    private static readonly List<MarketSession> December = Weekdays(new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 31));

    // The US market's sessions around Thanksgiving and Christmas 2026, as the exchange calendar lists them: no session
    // on Thursday 26 November or Friday 25 December, and a 13:00 close on 27 November and 24 December.
    private static readonly List<MarketSession> Holidays =
    [
        new(new DateOnly(2026, 11, 25), Open, Close, Read),
        new(new DateOnly(2026, 11, 27), Open, EarlyClose, Read),
        new(new DateOnly(2026, 11, 30), Open, Close, Read),
        new(new DateOnly(2026, 12, 23), Open, Close, Read),
        new(new DateOnly(2026, 12, 24), Open, EarlyClose, Read),
        new(new DateOnly(2026, 12, 28), Open, Close, Read),
    ];

    [Theory]
    [InlineData(9, 0, 9, 30)]
    [InlineData(9, 30, 9, 30)]
    [InlineData(9, 31, 9, 45)]
    [InlineData(10, 44, 10, 45)]
    [InlineData(15, 50, 16, 0)]
    public void Next_ShouldBeTheNextQuarterHourOfTheSession_WhenTheMarketOpensToday(int hour, int minute, int nextHour, int nextMinute)
    {
        var next = ScanSchedule.Next(NewYork(1, hour, minute), Fifteen, December);

        next.Should().Be(NewYork(1, nextHour, nextMinute).ToUniversalTime());
    }

    [Fact]
    public void Next_ShouldBeTomorrowsOpen_AfterTheClose()
    {
        ScanSchedule.Next(NewYork(1, 16, 0, 1), Fifteen, December).Should().Be(NewYork(2, 9, 30).ToUniversalTime());
    }

    [Fact]
    public void Next_ShouldSkipTheWeekend()
    {
        // Friday 2026-12-04 after the close, to Monday 2026-12-07 at the open.
        ScanSchedule.Next(NewYork(4, 17, 0), Fifteen, December).Should().Be(NewYork(7, 9, 30).ToUniversalTime());
        ScanSchedule.Next(NewYork(5, 11, 0), Fifteen, December).Should().Be(NewYork(7, 9, 30).ToUniversalTime());
    }

    [Fact]
    public void Next_ShouldFollowTheNewYorkClock_AcrossADaylightSavingChange()
    {
        // 2027-03-15 is the Monday after the change: the open is 13:30 UTC, not 14:30.
        var friday = new DateTimeOffset(2027, 3, 12, 22, 0, 0, TimeSpan.Zero);
        var sessions = Weekdays(new DateOnly(2027, 3, 8), new DateOnly(2027, 3, 19));

        ScanSchedule.Next(friday, Fifteen, sessions).Should().Be(new DateTimeOffset(2027, 3, 15, 13, 30, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Next_ShouldSkipThanksgiving_WhenTheCalendarHasNoSessionThatDay()
    {
        // Wednesday 25 November after the close: Thursday is Thanksgiving, so the next slot is Friday's open.
        ScanSchedule.Next(On(11, 25, 16, 0, 1), Fifteen, Holidays).Should().Be(On(11, 27, 9, 30).ToUniversalTime());
        ScanSchedule.Next(On(11, 26, 10, 0), Fifteen, Holidays).Should().Be(On(11, 27, 9, 30).ToUniversalTime());
    }

    [Fact]
    public void Next_ShouldSkipChristmasDay_WhenTheCalendarHasNoSessionThatDay()
    {
        ScanSchedule.Next(NewYork(25, 10, 29, 50), Fifteen, Holidays).Should().Be(NewYork(28, 9, 30).ToUniversalTime());
    }

    [Theory]
    [InlineData(11, 27, 12, 50, 11, 27, 13, 0)]
    [InlineData(11, 27, 13, 0, 11, 27, 13, 0)]
    [InlineData(11, 27, 15, 0, 11, 30, 9, 30)]
    [InlineData(12, 24, 13, 5, 12, 28, 9, 30)]
    public void Next_ShouldStartNoScanAfterAnEarlyClose_WhenTheSessionClosesAt13(
        int month, int day, int hour, int minute, int nextMonth, int nextDay, int nextHour, int nextMinute)
    {
        var next = ScanSchedule.Next(On(month, day, hour, minute), Fifteen, Holidays);

        next.Should().Be(On(nextMonth, nextDay, nextHour, nextMinute).ToUniversalTime());
    }

    [Fact]
    public void Next_ShouldStartNoScanAfterAnEarlyClose_WhenASecondPastIt()
    {
        ScanSchedule.Next(On(11, 27, 13, 0, 1), Fifteen, Holidays).Should().Be(On(11, 30, 9, 30).ToUniversalTime());
    }

    [Fact]
    public void Next_ShouldBeNull_WhenTheCalendarHoldsNoSessionAfterTheInstant()
    {
        ScanSchedule.Next(NewYork(28, 16, 1), Fifteen, Holidays).Should().BeNull();
        ScanSchedule.Next(NewYork(1, 10, 0), Fifteen, []).Should().BeNull();
    }

    [Fact]
    public void Next_ShouldIgnoreTheOrderOfTheSessions_WhenTheCalendarIsNotSorted()
    {
        var shuffled = Holidays.AsEnumerable().Reverse().ToList();

        ScanSchedule.Next(On(11, 25, 16, 0, 1), Fifteen, shuffled).Should().Be(On(11, 27, 9, 30).ToUniversalTime());
    }

    [Fact]
    public void Next_ShouldRefuseAnIntervalThatIsNotPositive()
    {
        var act = () => ScanSchedule.Next(NewYork(1, 10, 0), TimeSpan.Zero, December);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
