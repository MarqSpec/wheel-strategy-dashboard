namespace MarqSpec.WheelStrategyDashboard.Core.Scanning;

// reference: REQUIREMENTS.md FR-4 (D-5);
/// <summary>
/// Which tickers a run read, from where it began and where it stopped: it reads A to Z from its start ticker and
/// wraps round to the top (<see cref="ScanOrder"/>), so what it read is that stretch of the alphabet.
/// </summary>
public static class ScanSlices
{
    /// <summary>
    /// True when a run that began at <paramref name="startTicker"/> (null: the top) and stopped before
    /// <paramref name="nextTicker"/> (null: it went through its whole list) reached <paramref name="ticker"/>,
    /// listed or not.
    /// </summary>
    public static bool Read(string? startTicker, string? nextTicker, string ticker)
    {
        ArgumentNullException.ThrowIfNull(ticker);
        if (nextTicker is null)
        {
            return true;
        }

        var start = startTicker ?? string.Empty;
        var fromStart = string.CompareOrdinal(ticker, start) >= 0;
        var beforeNext = string.CompareOrdinal(ticker, nextTicker) < 0;
        return string.CompareOrdinal(start, nextTicker) <= 0 ? fromStart && beforeNext : fromStart || beforeNext;
    }
}
