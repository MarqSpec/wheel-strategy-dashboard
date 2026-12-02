using MarqSpec.WheelStrategyDashboard.Providers;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Providers;

public class ProvenanceTests
{
    [Fact]
    public void Constructor_ShouldKeepTheAsOfTime_WhenItIsUtc()
    {
        var asOf = new DateTimeOffset(2026, 11, 27, 15, 30, 0, TimeSpan.Zero);

        new Provenance("synthetic", Freshness.Simulated, asOf).AsOf.Should().Be(asOf);
    }

    [Fact]
    public void Constructor_ShouldThrowArgumentException_WhenTheAsOfTimeIsNotUtc()
    {
        var act = () => new Provenance("alpaca", Freshness.Delayed,
            new DateTimeOffset(2026, 11, 27, 10, 30, 0, TimeSpan.FromHours(-5)));

        act.Should().Throw<ArgumentException>().WithParameterName("AsOf");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Constructor_ShouldThrowArgumentException_WhenTheSourceIsBlank(string source)
    {
        var act = () => new Provenance(source, Freshness.Live, DateTimeOffset.UnixEpoch);

        act.Should().Throw<ArgumentException>().WithParameterName("Source");
    }
}
