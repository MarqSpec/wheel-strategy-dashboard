using MarqSpec.WheelStrategyDashboard.Core.Scanning;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Scanning;

// reference: REQUIREMENTS.md FR-4 (D-5);
public class ScanSlicesTests
{
    [Theory]
    [InlineData("ACME", true)]
    [InlineData("INIT", true)]
    [InlineData("STRK", false)]
    [InlineData("WHLX", false)]
    public void Read_ShouldCoverFromTheTopUpToWhereItStopped_WhenTheRunBeganAtTheTop(string ticker, bool read) =>
        ScanSlices.Read(startTicker: null, nextTicker: "STRK", ticker).Should().Be(read);

    [Theory]
    [InlineData("STRK", true)]
    [InlineData("WHLX", true)]
    [InlineData("ACME", true)]
    [InlineData("GLBX", false)]
    [InlineData("INIT", false)]
    public void Read_ShouldWrapRoundToTheTop_WhenTheRunBeganPartWayAndStoppedBeforeItsStart(string ticker, bool read) =>
        ScanSlices.Read(startTicker: "STRK", nextTicker: "GLBX", ticker).Should().Be(read);

    [Theory]
    [InlineData("GLBX", true)]
    [InlineData("INIT", true)]
    [InlineData("STRK", false)]
    [InlineData("ACME", false)]
    public void Read_ShouldCoverOnlyItsStretch_WhenTheRunBeganAndStoppedPartWay(string ticker, bool read) =>
        ScanSlices.Read(startTicker: "GLBX", nextTicker: "STRK", ticker).Should().Be(read);

    [Fact]
    public void Read_ShouldCoverEveryTicker_WhenTheRunWentThroughItsWholeList() =>
        ScanSlices.Read(startTicker: "STRK", nextTicker: null, "ACME").Should().BeTrue();

    [Fact]
    public void Read_ShouldCoverNothing_WhenTheRunStoppedWhereItBegan() =>
        ScanSlices.Read(startTicker: "STRK", nextTicker: "STRK", "STRK").Should().BeFalse();
}
