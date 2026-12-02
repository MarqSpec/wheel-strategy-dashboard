using MarqSpec.WheelStrategyDashboard.Providers;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Providers;

public class TickerTests
{
    [Theory]
    [InlineData("ACME", "ACME")]
    [InlineData("acme", "ACME")]
    [InlineData(" glbx ", "GLBX")]
    [InlineData("BRK.B", "BRK.B")]
    public void Parse_ShouldNormaliseToUpperCase_WhenTheSymbolIsValid(string raw, string expected)
    {
        Ticker.Parse(raw).Value.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1ACME")]
    [InlineData("AC ME")]
    [InlineData("ACME/WS")]
    [InlineData("ABCDEFGHIJK")]
    [InlineData("ACME;DROP")]
    public void Parse_ShouldThrowFormatException_WhenTheSymbolIsMalformed(string raw)
    {
        var act = () => Ticker.Parse(raw);

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void TryParse_ShouldReturnFalse_WhenTheSymbolIsNull()
    {
        Ticker.TryParse(null, out _).Should().BeFalse();
    }
}
