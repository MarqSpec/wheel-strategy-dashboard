using FluentAssertions;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.RuleSets;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.RuleSets;

// reference: REQUIREMENTS.md FR-26;
public class RuleSetInputTests
{
    private static RuleSetInput With(EntryRules? entry = null, Cutoffs? cutoffs = null, string name = "Conservative") =>
        new(name, new RuleSet { Entry = entry ?? new EntryRules(), Cutoffs = cutoffs ?? new Cutoffs() });

    [Fact]
    public void Errors_ShouldBeEmpty_WhenTheRuleSetIsThePrdDefault()
    {
        With().Errors().Should().BeEmpty();
    }

    [Theory]
    [InlineData("", "name")]
    [InlineData("   ", "name")]
    public void Errors_ShouldNameTheName_WhenItIsBlank(string name, string field)
    {
        With(name: name).Errors().Keys.Should().Equal(field);
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(101, true)]
    public void Errors_ShouldHoldTheNameToOneHundredCharacters_WhenItIsLong(int length, bool refused)
    {
        With(name: new string('n', length)).Errors().ContainsKey("name").Should().Be(refused);
    }

    public static TheoryData<string, RuleSetInput, RuleSetInput> Bounds => new()
    {
        // The rule model's own bounds (FR-11): the last value kept, then the first refused.
        { "rules.entry.minDaysToExpiry", With(new EntryRules { MinDaysToExpiry = 0 }), With(new EntryRules { MinDaysToExpiry = -1 }) },
        { "rules.entry.maxDaysToExpiry", With(new EntryRules { MinDaysToExpiry = 45, MaxDaysToExpiry = 45 }), With(new EntryRules { MinDaysToExpiry = 46 }) },
        { "rules.entry.minDelta", With(new EntryRules { MinDelta = 0.000001m }), With(new EntryRules { MinDelta = 0m }) },
        { "rules.entry.maxDelta", With(new EntryRules { MaxDelta = 1m }), With(new EntryRules { MaxDelta = 1.000001m }) },
        { "rules.entry.minOpenInterest", With(new EntryRules { MinOpenInterest = 0 }), With(new EntryRules { MinOpenInterest = -1 }) },
        { "rules.entry.maxSpreadPercent", With(new EntryRules { MaxSpreadPercent = 0m }), With(new EntryRules { MaxSpreadPercent = -0.000001m }) },
        { "rules.cutoffs.profitTakePercent", With(cutoffs: new Cutoffs { ProfitTakePercent = 100m }), With(cutoffs: new Cutoffs { ProfitTakePercent = 100.000001m }) },
        { "rules.cutoffs.rollAtDaysToExpiry", With(cutoffs: new Cutoffs { RollAtDaysToExpiry = 0 }), With(cutoffs: new Cutoffs { RollAtDaysToExpiry = -1 }) },
        { "rules.cutoffs.stopLossMultiple", With(cutoffs: new Cutoffs { StopLossMultiple = 0.000001m }), With(cutoffs: new Cutoffs { StopLossMultiple = 0m }) },

        // The ceilings a stored rule set is held to.
        { "rules.entry.maxDaysToExpiry", With(new EntryRules { MaxDaysToExpiry = 1095 }), With(new EntryRules { MaxDaysToExpiry = 1096 }) },
        { "rules.entry.minOpenInterest", With(new EntryRules { MinOpenInterest = 1_000_000 }), With(new EntryRules { MinOpenInterest = 1_000_001 }) },
        { "rules.entry.maxSpreadPercent", With(new EntryRules { MaxSpreadPercent = 1000m }), With(new EntryRules { MaxSpreadPercent = 1000.000001m }) },
        { "rules.cutoffs.rollAtDaysToExpiry", With(cutoffs: new Cutoffs { RollAtDaysToExpiry = 1095 }), With(cutoffs: new Cutoffs { RollAtDaysToExpiry = 1096 }) },
        { "rules.cutoffs.stopLossMultiple", With(cutoffs: new Cutoffs { StopLossMultiple = 100m }), With(cutoffs: new Cutoffs { StopLossMultiple = 100.000001m }) },
        { "rules.entry.minDelta", With(new EntryRules { MinDelta = 0.250001m }), With(new EntryRules { MinDelta = 0.2500001m }) },
    };

    [Theory]
    [MemberData(nameof(Bounds))]
    public void Errors_ShouldRefuseOnlyPastTheBound_WhenAFieldMeetsItsBound(string field, RuleSetInput kept, RuleSetInput refused)
    {
        kept.Errors().Should().BeEmpty();
        refused.Errors().Keys.Should().Equal(field);
    }

    [Fact]
    public void Errors_ShouldNameTheMaximumDelta_WhenTheMinimumIsAboveIt()
    {
        var errors = With(new EntryRules { MinDelta = 0.35m }).Errors();

        errors.Keys.Should().Equal("rules.entry.maxDelta");
        errors["rules.entry.maxDelta"].Should().ContainSingle().Which.Should().Contain("minimum delta");
    }
}
