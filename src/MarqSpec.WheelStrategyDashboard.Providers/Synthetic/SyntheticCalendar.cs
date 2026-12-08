namespace MarqSpec.WheelStrategyDashboard.Providers.Synthetic;

/// <summary>
/// The synthetic market's fixed calendar (D-29): it trades weekdays from 09:30 to 16:00 New York time, except four
/// holidays a year, each moved to the Friday before when it falls on a Saturday and the Monday after on a Sunday:
/// New Year's Day, Independence Day, Thanksgiving (the fourth Thursday of November) and Christmas Day. It closes at
/// 13:00 on the day after Thanksgiving, and on 3 July and 24 December when they are sessions. It is a stand-in, not the
/// exchange's list, and the same every year, so a test can name its dates.
/// </summary>
public static class SyntheticCalendar
{
    /// <summary>The regular open.</summary>
    public static readonly TimeOnly Open = new(9, 30);

    /// <summary>The regular close.</summary>
    public static readonly TimeOnly Close = new(16, 0);

    /// <summary>The close of an early-close session.</summary>
    public static readonly TimeOnly EarlyClose = new(13, 0);

    /// <summary>The close of <paramref name="day"/>'s session; null when the synthetic market does not trade that day.</summary>
    public static TimeOnly? CloseOf(DateOnly day)
    {
        if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || IsHoliday(day))
        {
            return null;
        }

        var early = day == Thanksgiving(day.Year).AddDays(1)
            || (day.Month == 7 && day.Day == 3)
            || (day.Month == 12 && day.Day == 24);
        return early ? EarlyClose : Close;
    }

    private static bool IsHoliday(DateOnly day) =>
        Holidays(day.Year).Contains(day) || Holidays(day.Year + 1).Contains(day);

    // A year's four holidays, on the day observed; New Year's Day on a Saturday is observed in the year before.
    private static IEnumerable<DateOnly> Holidays(int year) =>
    [
        Observed(new DateOnly(year, 1, 1)),
        Observed(new DateOnly(year, 7, 4)),
        Thanksgiving(year),
        Observed(new DateOnly(year, 12, 25)),
    ];

    private static DateOnly Observed(DateOnly day) => day.DayOfWeek switch
    {
        DayOfWeek.Saturday => day.AddDays(-1),
        DayOfWeek.Sunday => day.AddDays(1),
        _ => day,
    };

    private static DateOnly Thanksgiving(int year)
    {
        var first = new DateOnly(year, 11, 1);
        var toThursday = ((int)DayOfWeek.Thursday - (int)first.DayOfWeek + 7) % 7;
        return first.AddDays(toThursday + 21);
    }
}
