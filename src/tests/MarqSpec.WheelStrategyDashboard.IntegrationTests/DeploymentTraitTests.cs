using System.Reflection;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests;

/// <summary>
/// Every test class declares what it needs with a <c>Deployment</c> trait, or the pull-request filter
/// (<c>Deployment=None</c>) silently skips it.
/// </summary>
[Trait("Deployment", "None")]
public sealed class DeploymentTraitTests
{
    [Fact]
    public void TestClasses_ShouldEachCarryADeploymentTrait_WhenTheyHoldTests()
    {
        // An abstract suite never runs on its own: xUnit runs its facts on each concrete class that inherits
        // them, and that class is the one the filter reads, so it is the one that must carry the trait.
        var untagged = typeof(DeploymentTraitTests).Assembly.GetTypes()
            .Where(t => !t.IsAbstract)
            .Where(t => t.GetMethods().Any(m => m.GetCustomAttributes<FactAttribute>().Any()))
            .Where(t => !HasDeploymentTrait(t))
            .Select(t => t.FullName);

        untagged.Should().BeEmpty();
    }

    // xUnit 2 keeps a trait's name only in its constructor arguments, so read them from the metadata.
    private static bool HasDeploymentTrait(Type type) =>
        type.GetCustomAttributesData().Any(a =>
            a.AttributeType == typeof(TraitAttribute)
            && a.ConstructorArguments.Count == 2
            && a.ConstructorArguments[0].Value as string == "Deployment");
}
