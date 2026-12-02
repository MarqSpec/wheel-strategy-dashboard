using System.ComponentModel.DataAnnotations;
using MarqSpec.WheelStrategyDashboard.Core.History;

namespace MarqSpec.WheelStrategyDashboard.Api.History;

// reference: REQUIREMENTS.md FR-12, NFR-3;
/// <summary>
/// The History settings, bound from the <c>History</c> section (<c>History__FollowingDays</c> and so on). A value out
/// of range stops the host at start-up.
/// </summary>
public sealed class HistoryOptions
{
    public const string SectionName = "History";

    /// <summary>
    /// The trading days after a cutoff fired over which the underlying's change is measured. Default 10; at most 10,
    /// since a put's path runs <see cref="PutPathReader.SettleDays"/> calendar days past expiry.
    /// </summary>
    [Range(1, 10)]
    public int FollowingDays { get; set; } = HistoryService.DefaultFollowingDays;

    /// <summary>Whether the job that reads each expired put's path runs; on by default.</summary>
    public bool ReadEnabled { get; set; } = true;

    /// <summary>Minutes between the job's passes. Default 60.</summary>
    [Range(5, 1440)]
    public int ReadIntervalMinutes { get; set; } = 60;

    /// <summary>The most puts one pass reads from the provider, so a long backlog never meets the rate limit in one go. Default 100.</summary>
    [Range(1, 1000)]
    public int ReadBatch { get; set; } = 100;
}
