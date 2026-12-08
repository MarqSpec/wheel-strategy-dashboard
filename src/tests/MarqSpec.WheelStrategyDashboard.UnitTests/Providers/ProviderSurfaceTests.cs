using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using MarqSpec.WheelStrategyDashboard.Providers;
using Refit;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Providers;

// D-8 and FR-18: the provider surface reads only. A critical path (CONVENTIONS.md §8.0).
public partial class ProviderSurfaceTests
{
    [Fact]
    public void IMarketDataProvider_ShouldDeclareOnlyGetMethods_WhenItsMethodsAreListed()
    {
        var methods = typeof(IMarketDataProvider).GetMethods().Select(m => m.Name).ToList();

        methods.Should().NotBeEmpty();
        methods.Should().OnlyContain(name => ReadMethod().IsMatch(name));
    }

    [Fact]
    public void ProvidersAssembly_ShouldDeclareNoTypeOrMemberNamedForOrders_WhenItsSurfaceIsListed()
    {
        var names = typeof(IMarketDataProvider).Assembly.GetTypes()
            .Where(t => t.Namespace?.StartsWith("MarqSpec.WheelStrategyDashboard.Providers", StringComparison.Ordinal) == true
                && t.GetCustomAttribute<CompilerGeneratedAttribute>() is null)
            .SelectMany(t => t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
                    | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Select(m => m.Name)
                .Append(t.Name))
            .ToList();

        names.Should().NotBeEmpty();
        names.Should().NotContain(name => OrderWord().IsMatch(name));
    }

    private static IEnumerable<MethodInfo> VendorCalls() =>
        typeof(IMarketDataProvider).Assembly.GetTypes()
            .Where(t => t.IsInterface)
            .SelectMany(t => t.GetMethods())
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any());

    [Fact]
    public void VendorClients_ShouldDeclareOnlyGets_WhenEveryRefitMethodIsListed()
    {
        var verbs = VendorCalls().SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()).ToList();

        verbs.Should().NotBeEmpty();
        verbs.Should().AllBeOfType<GetAttribute>();
    }

    [Fact]
    public void VendorClients_ShouldCallOnlyTheDocumentedReadEndpoints_WhenEveryRefitPathIsListed()
    {
        var paths = VendorCalls().SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()).Select(a => a.Path);

        // INTERFACES.md A.2: the whole of what the adapter may call.
        paths.Should().BeEquivalentTo(
            "/v2/stocks/{symbol}/snapshot",
            "/v2/stocks/{symbol}/bars",
            "/v1beta1/options/snapshots/{underlying}",
            "/v1beta1/options/bars",
            "/v1/corporate-actions",
            "/v2/assets",
            "/v2/options/contracts",
            "/v2/calendar");
    }

    [GeneratedRegex(@"^Get[A-Za-z]+Async\z")]
    private static partial Regex ReadMethod();

    [GeneratedRegex("order|position|exercise|liquidat", RegexOptions.IgnoreCase)]
    private static partial Regex OrderWord();
}
