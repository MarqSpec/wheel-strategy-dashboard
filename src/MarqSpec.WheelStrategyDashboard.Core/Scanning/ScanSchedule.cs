using MarqSpec.WheelStrategyDashboard.Core.Positions;

namespace MarqSpec.WheelStrategyDashboard.Core.Scanning;

// reference: REQUIREMENTS.md FR-4 (D-5);
/// <summary>
/// When the scheduled scan runs: weekdays from the 09:30 open to the 16:00 close, New York time, on slots counted
/// from the open. Exchange holidays are not known here, so a holiday is scanned like any weekday.
/// </summary>
public static class ScanSchedule
{
    private static readonly TimeSpan Open = new(9, 30, 0);
    private static readonly TimeSpan Close = new(16, 0, 0);

    /// <summary>Whether <paramref name="instant"/> falls in a session, the open and the close included.</summary>
    public static bool IsOpen(DateTimeOffset instant)
    {
        var local = MarketDate.ToNewYork(instant);
        return IsTradingDay(DateOnly.FromDateTime(local.DateTime)) && local.TimeOfDay >= Open && local.TimeOfDay <= Close;
    }

    /// <summary>The first slot at or after <paramref name="instant"/>, in UTC.</summary>
    public static DateTimeOffset Next(DateTimeOffset instant, TimeSpan interval)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);

        var local = MarketDate.ToNewYork(instant);
        var day = DateOnly.FromDateTime(local.DateTime);
        for (var tries = 0; tries < 8; tries++, day = day.AddDays(1))
        {
            if (!IsTradingDay(day))
            {
                continue;
            }

            var opens = MarketDate.AtNewYork(day, Open);
            if (instant <= opens)
            {
                return opens.ToUniversalTime();
            }

            var slots = Math.Ceiling((instant - opens).Ticks / (double)interval.Ticks);
            var slot = opens + TimeSpan.FromTicks((long)slots * interval.Ticks);
            if (slot <= MarketDate.AtNewYork(day, Close))
            {
                return slot.ToUniversalTime();
            }
        }

        throw new InvalidOperationException("No session falls within a week.");
    }

    private static bool IsTradingDay(DateOnly day) => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
}
