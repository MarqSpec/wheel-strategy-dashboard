using MarqSpec.WheelStrategyDashboard.Api.Auth;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Auth;

public class DevelopmentHostsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a;*")]
    public void IsWildcard_ShouldBeTrue_WhenTheListIsEmptyOrContainsAStar(string? allowedHosts)
    {
        DevelopmentHosts.IsWildcard(allowedHosts).Should().BeTrue();
    }

    // A list of separators leaves no host after splitting, and the host filter then answers every Host.
    [Theory]
    [InlineData(";")]
    [InlineData(";;")]
    [InlineData("; ;")]
    public void IsWildcard_ShouldBeTrue_WhenTheListHoldsOnlySeparators(string allowedHosts)
    {
        DevelopmentHosts.IsWildcard(allowedHosts).Should().BeTrue();
    }

    [Fact]
    public void IsWildcard_ShouldBeFalse_WhenEveryHostIsNamed()
    {
        DevelopmentHosts.IsWildcard("localhost;127.0.0.1").Should().BeFalse();
    }

    // Empty entries beside a named host are dropped, and the named host still counts.
    [Fact]
    public void IsWildcard_ShouldBeFalse_WhenANamedHostSitsBetweenSeparators()
    {
        DevelopmentHosts.IsWildcard("; localhost ;").Should().BeFalse();
    }
}
