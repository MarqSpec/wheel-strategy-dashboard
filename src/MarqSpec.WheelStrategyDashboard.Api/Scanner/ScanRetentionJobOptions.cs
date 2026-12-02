using System.ComponentModel.DataAnnotations;
using MarqSpec.WheelStrategyDashboard.Core.Data;

namespace MarqSpec.WheelStrategyDashboard.Api.Scanner;

// reference: REQUIREMENTS.md FR-5 (D-6), FR-10;
/// <summary>
/// When the scan-retention purge runs, bound from the <c>ScanRetention</c> section beside
/// <see cref="ScanRetentionOptions"/> (<c>ScanRetention__PurgeIntervalHours</c> and so on). A value out of range
/// stops the host at start-up. The interval and the batch are operational defaults: the issue names "once a day"
/// as an example and names no batch, so both are open for the maintainer.
/// </summary>
public sealed class ScanRetentionJobOptions
{
    /// <summary>The <c>ScanRetention</c> section, shared with <see cref="ScanRetentionOptions"/>.</summary>
    public const string SectionName = ScanRetentionOptions.SectionName;

    /// <summary>Whether the purge job runs. On by default, so the retention period is applied.</summary>
    public bool PurgeEnabled { get; set; } = true;

    /// <summary>
    /// Hours between passes. Default 24, the issue's example of once a day; 1 to 168. The maintainer has not
    /// confirmed the interval.
    /// </summary>
    [Range(1, 168)]
    public int PurgeIntervalHours { get; set; } = 24;

    /// <summary>
    /// Most rows of one kind a single delete removes. Default <see cref="ScanRetentionExtensions.DefaultBatchSize"/>,
    /// the same kind of bound as <c>History__ReadBatch</c>; 1 to 1000. Not a retention rule.
    /// </summary>
    [Range(1, 1000)]
    public int PurgeBatch { get; set; } = ScanRetentionExtensions.DefaultBatchSize;
}
