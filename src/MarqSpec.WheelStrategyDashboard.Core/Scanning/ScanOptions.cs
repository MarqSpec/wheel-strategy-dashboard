namespace MarqSpec.WheelStrategyDashboard.Core.Scanning;

// reference: REQUIREMENTS.md FR-4, NFR-3;
/// <summary>How a scan backs off a rate limit and how much history it stores with each candidate.</summary>
public sealed record ScanOptions
{
    /// <summary>The defaults: two waits on a rate limit, 5 s then 10 s unless the vendor says, never above 60 s.</summary>
    public static ScanOptions Default { get; } = new();

    /// <summary>How many times one ticker is tried again after the provider reports its rate limit, beyond the provider's own retries.</summary>
    public int RateLimitRetries { get; init; } = 2;

    /// <summary>The first wait when the vendor gives no <c>Retry-After</c>; each later one doubles.</summary>
    public TimeSpan RateLimitBackoff { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The longest single wait, whatever the vendor asks.</summary>
    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Daily closes stored with each candidate (FR-7).</summary>
    public int Closes { get; init; } = 90;

    /// <summary>Calendar days of the put's liquidity stored with each candidate (FR-7).</summary>
    public int LiquidityDays { get; init; } = 30;
}
