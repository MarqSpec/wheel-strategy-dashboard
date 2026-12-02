using System.ComponentModel;
using System.Reflection;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Providers;

/// <summary>
/// A fact of the provider contract. It is skipped when the test is discovered, with the reason its concrete class
/// declares in <see cref="RequiresEnvironmentAttribute"/>, so every runner and logger reports it as Skipped
/// rather than as a test that ran; with the environment set it runs as an ordinary fact.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
[XunitTestCaseDiscoverer(
    "MarqSpec.WheelStrategyDashboard.IntegrationTests.Providers.ProviderContractFactDiscoverer",
    "MarqSpec.WheelStrategyDashboard.IntegrationTests")]
public sealed class ProviderContractFactAttribute : FactAttribute;

/// <summary>
/// The environment variables a contract class needs, every one set to a non-blank value, and the reason its tests
/// are skipped without them.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class RequiresEnvironmentAttribute(string reason, params string[] variables) : Attribute
{
    public string Reason { get; } = reason;

    public IReadOnlyList<string> Variables { get; } = variables;

    /// <summary>The reason, when any variable is missing or blank here; otherwise null.</summary>
    public string? SkipReason() =>
        Variables.All(v => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(v))) ? null : Reason;
}

/// <summary>Discovers a <see cref="ProviderContractFactAttribute"/> as a <see cref="ProviderContractTestCase"/>.</summary>
public sealed class ProviderContractFactDiscoverer(IMessageSink diagnosticMessageSink) : FactDiscoverer(diagnosticMessageSink)
{
    protected override IXunitTestCase CreateTestCase(
        ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod, IAttributeInfo factAttribute) =>
        new ProviderContractTestCase(
            DiagnosticMessageSink,
            discoveryOptions.MethodDisplayOrDefault(),
            discoveryOptions.MethodDisplayOptionsOrDefault(),
            testMethod);
}

/// <summary>
/// A test case whose skip reason comes from the concrete test class (the class that inherits the contract), so the
/// same contract method is skipped for one provider and runs for another.
/// </summary>
public sealed class ProviderContractTestCase : XunitTestCase
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete("Called by the de-serializer only.", error: true)]
    public ProviderContractTestCase()
    {
    }

    public ProviderContractTestCase(
        IMessageSink diagnosticMessageSink,
        TestMethodDisplay defaultMethodDisplay,
        TestMethodDisplayOptions defaultMethodDisplayOptions,
        ITestMethod testMethod)
        : base(diagnosticMessageSink, defaultMethodDisplay, defaultMethodDisplayOptions, testMethod)
    {
    }

    // xUnit reads a null skip reason as "run the test"; its signature does not say so, hence the null-forgiving return.
    protected override string GetSkipReason(IAttributeInfo factAttribute) =>
        (base.GetSkipReason(factAttribute)
         ?? TestMethod.TestClass.Class.ToRuntimeType()?.GetCustomAttribute<RequiresEnvironmentAttribute>()?.SkipReason())!;
}
