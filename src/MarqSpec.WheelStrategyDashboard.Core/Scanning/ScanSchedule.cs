using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Providers;

namespace MarqSpec.WheelStrategyDashboard.Core.Scanning;

// reference: REQUIREMENTS.md FR-4 (D-5, D-29);
/// <summary>
/// When the scheduled scan runs: in each session of the provider's calendar, from its open to its close on the New York
/// clock, on slots counted from the open. A day with no session (a weekend or holiday) has no slot, and a session
/// that closes early has none after its close.
/// </summary>
public static class ScanSchedule
{
    /// <summary>
    /// The first slot at or after <paramref name="instant"/> in <paramref name="sessions"/>, in UTC; null when none of
    /// them has a slot that late.
    /// </summary>
    public static DateTimeOffset? Next(DateTimeOffset instant, TimeSpan interval, IEnumerable<MarketSession> sessions)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(sessions);

        var today = MarketDate.Of(instant);
        foreach (var session in sessions.Where(s => s.Date >= today).OrderBy(s => s.Date))
        {
            var opens = MarketDate.AtNewYork(session.Date, session.Open.ToTimeSpan());
            if (instant <= opens)
            {
                return opens.ToUniversalTime();
            }

            var slots = Math.Ceiling((instant - opens).Ticks / (double)interval.Ticks);
            var slot = opens + TimeSpan.FromTicks((long)slots * interval.Ticks);
            if (slot <= MarketDate.AtNewYork(session.Date, session.Close.ToTimeSpan()))
            {
                return slot.ToUniversalTime();
            }
        }

        return null;
    }
}
