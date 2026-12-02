using System.Globalization;
using MarqSpec.WheelStrategyDashboard.Core.Rules;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Rules;

// reference: REQUIREMENTS.md FR-3, FR-11;
public class EntryRulesTests
{
    // A put that meets every default rule: 35 DTE, delta -0.25, open interest 500, a 10% spread.
    private static readonly EntryCandidate Passing = new(DaysToExpiry: 35, Delta: -0.25m, OpenInterest: 500, Bid: 0.95m, Ask: 1.05m);

    private readonly EntryRules _rules = new();

    [Fact]
    public void Check_ShouldPass_WhenEveryRuleIsMet()
    {
        var check = _rules.Check(Passing);

        check.Passes.Should().BeTrue();
    }

    [Theory]
    [InlineData(30)]
    [InlineData(45)]
    public void Check_ShouldPassDaysToExpiry_WhenDteIsOnARangeEnd(int dte)
    {
        var check = _rules.Check(Passing with { DaysToExpiry = dte });

        check.Failed.Should().NotContain(EntryRule.DaysToExpiry);
    }

    [Theory]
    [InlineData(29)]
    [InlineData(46)]
    public void Check_ShouldFailDaysToExpiry_WhenDteIsOutsideTheRange(int dte)
    {
        var check = _rules.Check(Passing with { DaysToExpiry = dte });

        check.Failed.Should().Equal(EntryRule.DaysToExpiry);
    }

    [Theory]
    [InlineData("-0.20")]
    [InlineData("-0.30")]
    [InlineData("0.20")]
    [InlineData("0.30")]
    public void Check_ShouldPassDelta_WhenAbsoluteDeltaIsOnARangeEnd(string delta)
    {
        var check = _rules.Check(Passing with { Delta = decimal.Parse(delta, CultureInfo.InvariantCulture) });

        check.Failed.Should().NotContain(EntryRule.Delta);
    }

    [Theory]
    [InlineData("-0.19")]
    [InlineData("-0.31")]
    [InlineData("0.31")]
    public void Check_ShouldFailDelta_WhenAbsoluteDeltaIsOutsideTheRange(string delta)
    {
        var check = _rules.Check(Passing with { Delta = decimal.Parse(delta, CultureInfo.InvariantCulture) });

        check.Failed.Should().Equal(EntryRule.Delta);
    }

    [Fact]
    public void Check_ShouldFailDelta_WhenDeltaIsMissing()
    {
        var check = _rules.Check(Passing with { Delta = null });

        check.Failed.Should().Equal(EntryRule.Delta);
    }

    [Fact]
    public void Check_ShouldPassOpenInterest_WhenOpenInterestEqualsTheMinimum()
    {
        var check = _rules.Check(Passing with { OpenInterest = 100 });

        check.Passes.Should().BeTrue();
    }

    [Fact]
    public void Check_ShouldFailOpenInterest_WhenOpenInterestIsBelowTheMinimum()
    {
        var check = _rules.Check(Passing with { OpenInterest = 99 });

        check.Failed.Should().Equal(EntryRule.OpenInterest);
    }

    [Fact]
    public void Check_ShouldFailOpenInterest_WhenOpenInterestIsMissing()
    {
        var check = _rules.Check(Passing with { OpenInterest = null });

        check.Failed.Should().Equal(EntryRule.OpenInterest);
    }

    [Fact]
    public void Check_ShouldFailSpread_WhenSpreadIsWiderThanTheMaximum()
    {
        // 0.20 wide on a 1.90 mid is 10.5%.
        var check = _rules.Check(Passing with { Bid = 1.80m, Ask = 2.00m });

        check.Failed.Should().Equal(EntryRule.Spread);
    }

    [Fact]
    public void Check_ShouldFailSpread_WhenTheQuoteIsMissing()
    {
        var check = _rules.Check(Passing with { Bid = null });

        check.Failed.Should().Equal(EntryRule.Spread);
    }

    [Fact]
    public void Check_ShouldListEveryFailedRuleInOrder_WhenSeveralRulesFail()
    {
        var check = _rules.Check(new EntryCandidate(DaysToExpiry: 10, Delta: null, OpenInterest: 5, Bid: 0.50m, Ask: 1.50m));

        check.Failed.Should().Equal(EntryRule.DaysToExpiry, EntryRule.Delta, EntryRule.OpenInterest, EntryRule.Spread);
    }

    [Fact]
    public void Check_ShouldApplyConfiguredRules_WhenRulesAreChanged()
    {
        var rules = new EntryRules { MinDaysToExpiry = 7, MaxDaysToExpiry = 14 };

        var check = rules.Check(Passing);

        check.Failed.Should().Equal(EntryRule.DaysToExpiry);
    }
}
