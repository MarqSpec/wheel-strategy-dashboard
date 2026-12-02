using MarqSpec.WheelStrategyDashboard.Core.Scanning;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Scanning;

// reference: REQUIREMENTS.md FR-4 (D-5, every 15 minutes in market hours);
public class ScanScheduleTests
{
    private static readonly TimeSpan Fifteen = TimeSpan.FromMinutes(15);

    // 2026-12-01 is a Tuesday; New York is on EST (UTC-5) then.
    private static DateTimeOffset NewYork(int day, int hour, int minute, int second = 0) =>
        new(2026, 12, day, hour, minute, second, TimeSpan.FromHours(-5));

    [Theory]
    [InlineData(9, 0, 9, 30)]
    [InlineData(9, 30, 9, 30)]
    [InlineData(9, 31, 9, 45)]
    [InlineData(10, 44, 10, 45)]
    [InlineData(15, 50, 16, 0)]
    public void Next_ShouldBeTheNextQuarterHourOfTheSession_WhenTheMarketOpensToday(int hour, int minute, int nextHour, int nextMinute)
    {
        var next = ScanSchedule.Next(NewYork(1, hour, minute), Fifteen);

        next.Should().Be(NewYork(1, nextHour, nextMinute).ToUniversalTime());
    }

    [Fact]
    public void Next_ShouldBeTomorrowsOpen_AfterTheClose()
    {
        ScanSchedule.Next(NewYork(1, 16, 0, 1), Fifteen).Should().Be(NewYork(2, 9, 30).ToUniversalTime());
    }

    [Fact]
    public void Next_ShouldSkipTheWeekend()
    {
        // Friday 2026-12-04 after the close, to Monday 2026-12-07 at the open.
        ScanSchedule.Next(NewYork(4, 17, 0), Fifteen).Should().Be(NewYork(7, 9, 30).ToUniversalTime());
        ScanSchedule.Next(NewYork(5, 11, 0), Fifteen).Should().Be(NewYork(7, 9, 30).ToUniversalTime());
    }

    [Fact]
    public void Next_ShouldFollowTheNewYorkClock_AcrossADaylightSavingChange()
    {
        // 2027-03-15 is the Monday after the change: the open is 13:30 UTC, not 14:30.
        var friday = new DateTimeOffset(2027, 3, 12, 22, 0, 0, TimeSpan.Zero);

        ScanSchedule.Next(friday, Fifteen).Should().Be(new DateTimeOffset(2027, 3, 15, 13, 30, 0, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(1, 9, 29, false)]
    [InlineData(1, 9, 30, true)]
    [InlineData(1, 16, 0, true)]
    [InlineData(1, 16, 1, false)]
    [InlineData(5, 12, 0, false)]
    public void IsOpen_ShouldHoldTheSessionFromTheOpenToTheClose(int day, int hour, int minute, bool open)
    {
        ScanSchedule.IsOpen(NewYork(day, hour, minute)).Should().Be(open);
    }

    [Fact]
    public void Next_ShouldRefuseAnIntervalThatIsNotPositive()
    {
        var act = () => ScanSchedule.Next(NewYork(1, 10, 0), TimeSpan.Zero);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
