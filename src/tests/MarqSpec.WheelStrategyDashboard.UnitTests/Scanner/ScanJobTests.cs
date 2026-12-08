using MarqSpec.WheelStrategyDashboard.Api.Scanner;
using MarqSpec.WheelStrategyDashboard.Core.Scanning;
using MarqSpec.WheelStrategyDashboard.Providers;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Scanner;

// reference: REQUIREMENTS.md FR-4 (D-5, D-29);
public sealed class ScanJobTests
{
    // Thursday 2026-11-26, Thanksgiving, 10:00 in New York.
    private static readonly DateTimeOffset Thanksgiving = new(2026, 11, 26, 15, 0, 0, TimeSpan.Zero);
    private static readonly Provenance Read = new("synthetic", Freshness.Simulated, Thanksgiving);

    private static readonly IReadOnlyList<MarketSession> Sessions =
    [
        new(new DateOnly(2026, 11, 25), new TimeOnly(9, 30), new TimeOnly(16, 0), Read),
        new(new DateOnly(2026, 11, 27), new TimeOnly(9, 30), new TimeOnly(13, 0), Read),
    ];

    private static readonly ScannerOptions On = new() { ScheduleEnabled = true, IntervalMinutes = 15 };

    private static readonly ScanScheduleSettings Pinned =
        new(false, new ScanFilter { Version = ScanFilter.CurrentVersion, Cash = 20_000m }, Thanksgiving);

    [Fact]
    public void NextRun_ShouldBeTheNextSessionsOpen_WhenTodayIsAHoliday()
    {
        ScanJob.NextRun(On, Pinned, Sessions, Thanksgiving)
            .Should().Be(new DateTimeOffset(2026, 11, 27, 14, 30, 0, TimeSpan.Zero));
    }

    [Fact]
    public void NextRun_ShouldBeNull_WhenTheCalendarCouldNotBeRead()
    {
        ScanJob.NextRun(On, Pinned, sessions: null, Thanksgiving).Should().BeNull();
    }

    [Fact]
    public void NextRun_ShouldBeNull_WhenTheScheduleIsOff()
    {
        ScanJob.NextRun(new ScannerOptions { ScheduleEnabled = false }, Pinned, Sessions, Thanksgiving).Should().BeNull();
    }

    [Fact]
    public void NextRun_ShouldBeNull_WhenTheScheduleIsPaused()
    {
        ScanJob.NextRun(On, Pinned with { Paused = true }, Sessions, Thanksgiving).Should().BeNull();
    }

    [Fact]
    public void NextRun_ShouldBeNull_WhenNoFilterIsPinned()
    {
        ScanJob.NextRun(On, ScanScheduleSettings.Initial, Sessions, Thanksgiving).Should().BeNull();
    }
}
