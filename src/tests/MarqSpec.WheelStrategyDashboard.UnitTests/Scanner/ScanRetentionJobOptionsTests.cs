using System.ComponentModel.DataAnnotations;
using MarqSpec.WheelStrategyDashboard.Api.Scanner;
using MarqSpec.WheelStrategyDashboard.Core.Data;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Scanner;

public sealed class ScanRetentionJobOptionsTests
{
    [Fact]
    public void Defaults_ShouldRunOnceADayInBatchesOfTheCoreBound_WhenNotConfigured()
    {
        var options = new ScanRetentionJobOptions();

        options.PurgeEnabled.Should().BeTrue();
        options.PurgeIntervalHours.Should().Be(24);
        options.PurgeBatch.Should().Be(ScanRetentionExtensions.DefaultBatchSize);
        options.PurgeBatch.Should().Be(100);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(24)]
    [InlineData(168)]
    public void Validate_ShouldAcceptTheInterval_WhenItIsInRange(int hours)
    {
        Errors(new ScanRetentionJobOptions { PurgeIntervalHours = hours }).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(169)]
    public void Validate_ShouldRefuseTheInterval_WhenItIsOutOfRange(int hours)
    {
        Errors(new ScanRetentionJobOptions { PurgeIntervalHours = hours })
            .Should().ContainSingle(e => e.MemberNames.Contains(nameof(ScanRetentionJobOptions.PurgeIntervalHours)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(1000)]
    public void Validate_ShouldAcceptTheBatch_WhenItIsInRange(int batch)
    {
        Errors(new ScanRetentionJobOptions { PurgeBatch = batch }).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1001)]
    public void Validate_ShouldRefuseTheBatch_WhenItIsOutOfRange(int batch)
    {
        Errors(new ScanRetentionJobOptions { PurgeBatch = batch })
            .Should().ContainSingle(e => e.MemberNames.Contains(nameof(ScanRetentionJobOptions.PurgeBatch)));
    }

    private static List<ValidationResult> Errors(ScanRetentionJobOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);
        return results;
    }
}
