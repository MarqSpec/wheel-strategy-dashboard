using MarqSpec.WheelStrategyDashboard.Core.Scanning;
using MarqSpec.WheelStrategyDashboard.Providers;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Scanning;

// reference: REQUIREMENTS.md FR-4 (D-5);
public class ScanOrderTests
{
    private static readonly IReadOnlyList<OptionableAsset> Universe =
        [Asset("STRK"), Asset("ACME"), Asset("INIT"), Asset("GLBX"), Asset("ACME")];

    private static OptionableAsset Asset(string ticker) =>
        new(Ticker.Parse(ticker), ticker, "NYSE", new Provenance("synthetic", Freshness.Simulated, DateTimeOffset.UnixEpoch));

    private static string[] Tickers(IReadOnlyList<OptionableAsset> order) => [.. order.Select(a => a.Ticker.Value)];

    [Fact]
    public void Of_ShouldSortTheUniverseAToZOnce_WhenThereIsNoResumePoint()
    {
        Tickers(ScanOrder.Of(Universe, null)).Should().Equal("ACME", "GLBX", "INIT", "STRK");
    }

    [Theory]
    [InlineData("INIT", new[] { "INIT", "STRK", "ACME", "GLBX" })]
    [InlineData("HOOK", new[] { "INIT", "STRK", "ACME", "GLBX" })]
    [InlineData("ACME", new[] { "ACME", "GLBX", "INIT", "STRK" })]
    [InlineData("AAAA", new[] { "ACME", "GLBX", "INIT", "STRK" })]
    [InlineData("ZZZZ", new[] { "ACME", "GLBX", "INIT", "STRK" })]
    public void Of_ShouldBeginAtTheFirstTickerNotBeforeTheResumePoint_AndWrapRound(string resumeAt, string[] expected)
    {
        Tickers(ScanOrder.Of(Universe, resumeAt)).Should().Equal(expected);
    }

    [Fact]
    public void Of_ShouldReturnNothing_WhenTheUniverseIsEmpty()
    {
        ScanOrder.Of([], "INIT").Should().BeEmpty();
    }
}
