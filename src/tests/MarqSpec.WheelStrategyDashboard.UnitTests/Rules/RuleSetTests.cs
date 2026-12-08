using System.Globalization;
using MarqSpec.WheelStrategyDashboard.Core.Rules;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Rules;

// reference: REQUIREMENTS.md FR-3, FR-11;
public class RuleSetTests
{
    [Fact]
    public void Default_ShouldHoldThePrdEntryRules_WhenNothingIsChanged()
    {
        var entry = RuleSet.Default.Entry;

        entry.Should().BeEquivalentTo(new
        {
            MinDaysToExpiry = 30,
            MaxDaysToExpiry = 45,
            MinDelta = 0.20m,
            MaxDelta = 0.30m,
            MinOpenInterest = 100,
            MaxSpreadPercent = 10m,
        });
    }

    [Fact]
    public void Default_ShouldHoldThePrdCutoffs_WhenNothingIsChanged()
    {
        var cutoffs = RuleSet.Default.Cutoffs;

        cutoffs.Should().BeEquivalentTo(new
        {
            ProfitTakePercent = 50m,
            RollAtDaysToExpiry = 21,
            RollWhenStrikeTested = true,
            StopLossMultiple = 2m,
        });
    }

    [Fact]
    public void FieldErrors_ShouldKeyEachErrorByItsField_WhenAnEntryRuleAndACutoffAreOutOfBounds()
    {
        var rules = RuleSet.Default with
        {
            Entry = new EntryRules { MinOpenInterest = -1 },
            Cutoffs = new Cutoffs { StopLossMultiple = 0m },
        };

        var errors = rules.FieldErrors();

        errors.Select(e => e.Field).Should().Equal("entry.minOpenInterest", "cutoffs.stopLossMultiple");
        errors.Select(e => e.Message).Should().Equal(rules.Validate());
    }

    [Fact]
    public void Validate_ShouldReturnNoErrors_WhenTheRuleSetIsTheDefault()
    {
        var errors = RuleSet.Default.Validate();

        errors.Should().BeEmpty();
    }

    [Fact]
    public void Validate_ShouldReportDteRange_WhenMinimumDteExceedsMaximum()
    {
        var rules = RuleSet.Default with { Entry = new EntryRules { MinDaysToExpiry = 46 } };

        var errors = rules.Validate();

        errors.Should().ContainSingle().Which.Should().Contain("days to expiry");
    }

    [Fact]
    public void Validate_ShouldReportDeltaRange_WhenMinimumDeltaExceedsMaximum()
    {
        var rules = RuleSet.Default with { Entry = new EntryRules { MinDelta = 0.35m } };

        var errors = rules.Validate();

        errors.Should().ContainSingle().Which.Should().Contain("delta");
    }

    [Fact]
    public void Validate_ShouldReportDeltaRange_WhenMaximumDeltaIsAboveOne()
    {
        var rules = RuleSet.Default with { Entry = new EntryRules { MaxDelta = 1.01m } };

        var errors = rules.Validate();

        errors.Should().ContainSingle().Which.Should().Contain("delta");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("100.01")]
    public void Validate_ShouldReportProfitTake_WhenItIsOutsideZeroToHundredPercent(string percent)
    {
        var rules = RuleSet.Default with
        {
            Cutoffs = new Cutoffs { ProfitTakePercent = decimal.Parse(percent, CultureInfo.InvariantCulture) },
        };

        var errors = rules.Validate();

        errors.Should().ContainSingle().Which.Should().Contain("profit-take");
    }

    [Fact]
    public void Validate_ShouldAcceptProfitTake_WhenItIsHundredPercent()
    {
        var rules = RuleSet.Default with { Cutoffs = new Cutoffs { ProfitTakePercent = 100m } };

        var errors = rules.Validate();

        errors.Should().BeEmpty();
    }

    [Fact]
    public void Validate_ShouldReportStopLoss_WhenTheMultipleIsZero()
    {
        var rules = RuleSet.Default with { Cutoffs = new Cutoffs { StopLossMultiple = 0m } };

        var errors = rules.Validate();

        errors.Should().ContainSingle().Which.Should().Contain("stop-loss");
    }

    [Fact]
    public void Validate_ShouldReportEveryError_WhenEntryRulesAndCutoffsAreBothInvalid()
    {
        var rules = new RuleSet
        {
            Entry = new EntryRules { MinOpenInterest = -1 },
            Cutoffs = new Cutoffs { RollAtDaysToExpiry = -1 },
        };

        var errors = rules.Validate();

        errors.Should().HaveCount(2);
    }

    [Fact]
    public void Validate_ShouldReportMissingParts_WhenCutoffsAreNull()
    {
        var rules = RuleSet.Default with { Cutoffs = null! };

        var errors = rules.Validate();

        errors.Should().ContainSingle();
    }
}
