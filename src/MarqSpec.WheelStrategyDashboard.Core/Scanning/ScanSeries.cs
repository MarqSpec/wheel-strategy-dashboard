using System.Text.Json;

namespace MarqSpec.WheelStrategyDashboard.Core.Scanning;

/// <summary>One daily close of the underlying.</summary>
public sealed record ClosePoint(DateOnly Date, decimal Close);

/// <summary>One day of a put's liquidity; a value not known for the day is null (FR-17).</summary>
/// <param name="Date">The New York trading date.</param>
/// <param name="Volume">Contracts traded that day.</param>
/// <param name="OpenInterest">Open interest as a scan read it that day.</param>
/// <param name="SpreadPercent">The bid-ask spread as a percentage of mid, as a scan read it that day.</param>
public sealed record LiquidityPoint(DateOnly Date, long? Volume, long? OpenInterest, decimal? SpreadPercent);

// reference: REQUIREMENTS.md FR-7;
/// <summary>The sparkline series a candidate stores as JSON, written and read in one shape.</summary>
public static class ScanSeries
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Write(IReadOnlyList<ClosePoint> closes) => JsonSerializer.Serialize(closes, Options);

    public static string Write(IReadOnlyList<LiquidityPoint> liquidity) => JsonSerializer.Serialize(liquidity, Options);

    public static IReadOnlyList<ClosePoint> Closes(string json) =>
        JsonSerializer.Deserialize<List<ClosePoint>>(json, Options) ?? [];

    public static IReadOnlyList<LiquidityPoint> Liquidity(string json) =>
        JsonSerializer.Deserialize<List<LiquidityPoint>>(json, Options) ?? [];
}
