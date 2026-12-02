namespace MarqSpec.WheelStrategyDashboard.Core.Positions;

/// <summary>The calendar date of an instant on the US options market's clock, New York time.</summary>
public static class MarketDate
{
    private static readonly TimeZoneInfo Zone = Find();

    /// <summary>The New York date of <paramref name="instant"/>; the UTC date where the zone is unknown.</summary>
    public static DateOnly Of(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Zone).DateTime);

    /// <summary><paramref name="instant"/> on the New York clock, with that clock's offset.</summary>
    public static DateTimeOffset ToNewYork(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, Zone);

    /// <summary>The instant <paramref name="time"/> reads on the New York clock on <paramref name="date"/>.</summary>
    public static DateTimeOffset AtNewYork(DateOnly date, TimeSpan time)
    {
        var local = date.ToDateTime(TimeOnly.FromTimeSpan(time), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Zone.GetUtcOffset(local));
    }

    private static TimeZoneInfo Find()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }
}
