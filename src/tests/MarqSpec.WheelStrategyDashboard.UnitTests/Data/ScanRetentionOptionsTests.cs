using System.ComponentModel.DataAnnotations;
using MarqSpec.WheelStrategyDashboard.Core.Data;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Data;

public sealed class ScanRetentionOptionsTests
{
    [Fact]
    public void CandidateDays_ShouldDefaultToTwoYears_WhenNotConfigured()
    {
        new ScanRetentionOptions().CandidateDays.Should().Be(730);
    }

    [Fact]
    public void CutoffFor_ShouldBeTheRetentionPeriodBeforeNow_WhenGivenANow()
    {
        var now = new DateTimeOffset(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);

        new ScanRetentionOptions { CandidateDays = 30 }.CutoffFor(now)
            .Should().Be(new DateTimeOffset(2026, 10, 31, 15, 0, 0, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(730)]
    [InlineData(36500)]
    public void Validate_ShouldAccept_WhenTheDaysAreInRange(int days)
    {
        Errors(new ScanRetentionOptions { CandidateDays = days }).Should().BeEmpty();
    }

    // Zero or less would delete every candidate on the next purge, including the run that just finished.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(36501)]
    public void Validate_ShouldRefuse_WhenTheDaysAreOutOfRange(int days)
    {
        Errors(new ScanRetentionOptions { CandidateDays = days })
            .Should().ContainSingle(e => e.MemberNames.Contains(nameof(ScanRetentionOptions.CandidateDays)));
    }

    private static List<ValidationResult> Errors(ScanRetentionOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);
        return results;
    }
}
