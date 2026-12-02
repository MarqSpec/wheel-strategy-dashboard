using System.ComponentModel.DataAnnotations;
using MarqSpec.WheelStrategyDashboard.Core.Scanning;

namespace MarqSpec.WheelStrategyDashboard.Api.Scanner;

// reference: REQUIREMENTS.md FR-4 (D-5), NFR-3;
/// <summary>
/// The scan job's settings, bound from the <c>Scanner</c> section (<c>Scanner__IntervalMinutes</c> and so on). A
/// value out of range stops the host at start-up.
/// </summary>
public sealed class ScannerOptions
{
    public const string SectionName = "Scanner";

    /// <summary>Whether the scheduled scan runs; on by default. A scan on demand runs either way.</summary>
    public bool ScheduleEnabled { get; set; } = true;

    /// <summary>Minutes between scheduled scans in market hours, counted from the 09:30 open (D-5). Default 15.</summary>
    [Range(5, 60)]
    public int IntervalMinutes { get; set; } = 15;

    /// <summary>How many times one ticker is tried again after the provider's rate limit. Default 2.</summary>
    [Range(0, 5)]
    public int RateLimitRetries { get; set; } = 2;

    /// <summary>The first wait after a rate limit with no <c>Retry-After</c>, in seconds; each later one doubles. Default 5.</summary>
    [Range(0, 60)]
    public int RateLimitBackoffSeconds { get; set; } = 5;

    /// <summary>The longest single wait, in seconds. Default 60.</summary>
    [Range(0, 300)]
    public int MaxBackoffSeconds { get; set; } = 60;

    /// <summary>The settings the scan itself reads.</summary>
    public ScanOptions ToScanOptions() => ScanOptions.Default with
    {
        RateLimitRetries = RateLimitRetries,
        RateLimitBackoff = TimeSpan.FromSeconds(RateLimitBackoffSeconds),
        MaxBackoff = TimeSpan.FromSeconds(MaxBackoffSeconds),
    };
}
