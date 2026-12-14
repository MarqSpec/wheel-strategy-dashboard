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

    // Empty entries beside a named host are dropped, and the named host still counts. The host filter is given the
    // same trimmed list (Trimmed below), so the host counted here is the one it answers.
    [Fact]
    public void IsWildcard_ShouldBeFalse_WhenANamedHostSitsBetweenSeparators()
    {
        DevelopmentHosts.IsWildcard("; localhost ;").Should().BeFalse();
    }

    // Each entry is trimmed and empty entries dropped, so the host filter, which splits on ';' without trimming,
    // reads the same names IsWildcard counts.
    [Theory]
    [InlineData("localhost ;127.0.0.1", "localhost;127.0.0.1")]
    [InlineData(" localhost", "localhost")]
    [InlineData("; localhost ;", "localhost")]
    [InlineData(" localhost ; ; 127.0.0.1 ", "localhost;127.0.0.1")]
    [InlineData("localhost;127.0.0.1", "localhost;127.0.0.1")]
    [InlineData("a; * ", "a;*")]
    public void Trimmed_ShouldTrimEachEntryAndDropEmptyOnes(string allowedHosts, string expected)
    {
        DevelopmentHosts.Trimmed(allowedHosts).Should().Be(expected);
    }

    // A list that names no entry is left as configured: an empty list would make the host filter answer every Host.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(";")]
    [InlineData("; ;")]
    public void Trimmed_ShouldBeNull_WhenTheListNamesNoEntry(string? allowedHosts)
    {
        DevelopmentHosts.Trimmed(allowedHosts).Should().BeNull();
    }
}
