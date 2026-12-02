using MarqSpec.WheelStrategyDashboard.Providers;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Providers;

public class OptionSymbolTests
{
    [Fact]
    public void Parse_ShouldReadEveryOccField_WhenTheSymbolIsAPut()
    {
        var symbol = OptionSymbol.Parse("ACME261218P00042500");

        symbol.Should().BeEquivalentTo(new
        {
            Value = "ACME261218P00042500",
            Root = "ACME",
            Expiry = new DateOnly(2026, 12, 18),
            Right = OptionRight.Put,
            Strike = 42.5m,
        });
    }

    [Fact]
    public void Parse_ShouldReadACall_WhenTheRightIsC()
    {
        OptionSymbol.Parse("GLBX270115C01250000").Right.Should().Be(OptionRight.Call);
    }

    [Fact]
    public void Parse_ShouldKeepTheDigit_WhenTheRootIsAnAdjustedContract()
    {
        OptionSymbol.Parse("ACME1261218P00042500").Root.Should().Be("ACME1");
    }

    [Theory]
    [InlineData("")]
    [InlineData("ACME261218X00042500")]
    [InlineData("ACME261218P0004250")]
    [InlineData("ACME261318P00042500")]
    [InlineData("acme261218P00042500")]
    [InlineData("TOOLONGROOT261218P00042500")]
    [InlineData("ACME261218P00042500 ")]
    public void Parse_ShouldThrowFormatException_WhenTheSymbolIsMalformed(string raw)
    {
        var act = () => OptionSymbol.Parse(raw);

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void Create_ShouldRoundTripThroughParse_WhenTheStrikeHasCents()
    {
        var created = OptionSymbol.Create(Ticker.Parse("ACME"), new DateOnly(2026, 12, 18), OptionRight.Put, 42.5m);

        created.Value.Should().Be("ACME261218P00042500");
        OptionSymbol.Parse(created.Value).Should().Be(created);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(100000)]
    [InlineData(1.0005)]
    public void Create_ShouldThrowArgumentOutOfRange_WhenTheStrikeCannotBeEncoded(decimal strike)
    {
        var act = () => OptionSymbol.Create(Ticker.Parse("ACME"), new DateOnly(2026, 12, 18), OptionRight.Put, strike);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
