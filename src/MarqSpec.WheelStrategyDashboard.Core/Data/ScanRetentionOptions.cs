using System.ComponentModel.DataAnnotations;

namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>
/// How long stored scans are kept (D-6), bound from the <c>ScanRetention</c> configuration section. A candidate
/// a Wheel cycle is linked to is kept whatever its age (FR-10).
/// </summary>
public sealed class ScanRetentionOptions
{
    public const string SectionName = "ScanRetention";

    /// <summary>Days a scan run and its candidates are kept, counted from the run's start; 730 by default.</summary>
    [Range(1, 36500)]
    public int CandidateDays { get; set; } = 730;

    /// <summary>The start time before which a scan run is expired, as of <paramref name="now"/>.</summary>
    public DateTimeOffset CutoffFor(DateTimeOffset now) => now - TimeSpan.FromDays(CandidateDays);
}
