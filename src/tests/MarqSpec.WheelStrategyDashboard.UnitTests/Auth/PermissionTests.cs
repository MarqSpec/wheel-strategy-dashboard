using MarqSpec.WheelStrategyDashboard.Api.Auth;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Auth;

// The permission names are REQUIREMENTS.md §2's, character for character: a key's configuration names them.
public class PermissionTests
{
    private static readonly string[] PrdPermissionNames =
    [
        "scanner:read", "scanner:run", "positions:read", "positions:write",
        "rules:write", "history:read", "backtest:read", "backtest:run",
        "metrics:read",
    ];

    [Fact]
    public void ToWireName_ShouldMatchPrdPermissionTable_WhenEveryPermissionIsNamed()
    {
        var names = Enum.GetValues<ApiPermission>().Select(p => p.ToWireName());

        names.Should().BeEquivalentTo(PrdPermissionNames);
    }

    [Theory]
    [InlineData("scanner:read", ApiPermission.ScannerRead)]
    [InlineData("scanner:run", ApiPermission.ScannerRun)]
    [InlineData("positions:read", ApiPermission.PositionsRead)]
    [InlineData("positions:write", ApiPermission.PositionsWrite)]
    [InlineData("rules:write", ApiPermission.RulesWrite)]
    [InlineData("history:read", ApiPermission.HistoryRead)]
    [InlineData("backtest:read", ApiPermission.BacktestRead)]
    [InlineData("backtest:run", ApiPermission.BacktestRun)]
    [InlineData("metrics:read", ApiPermission.MetricsRead)]
    public void TryParse_ShouldReturnThePermission_WhenTheNameIsAPrdName(string name, ApiPermission expected)
    {
        PermissionNames.TryParse(name, out var parsed).Should().BeTrue();

        parsed.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Scanner:Read")]
    [InlineData(" scanner:read")]
    [InlineData("scanner:read ")]
    [InlineData("scanner:*")]
    [InlineData("*")]
    [InlineData("ScannerRead")]
    [InlineData("0")]
    [InlineData("orders:write")]
    public void TryParse_ShouldRefuse_WhenTheNameIsNotExactlyAPrdName(string? name)
    {
        PermissionNames.TryParse(name, out _).Should().BeFalse();
    }

    // D-8: no permission places, changes or cancels an order.
    [Fact]
    public void ToWireName_ShouldNameNoOrderOperation_WhenAnyPermissionIsNamed()
    {
        Enum.GetValues<ApiPermission>()
            .Select(p => p.ToWireName())
            .Should().NotContain(name => name.Contains("order", StringComparison.OrdinalIgnoreCase)
                || name.Contains("trade", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TryGetGroup_ShouldReturnEveryPermission_WhenTheGroupIsOwner()
    {
        PermissionNames.TryGetGroup("Owner", out var permissions).Should().BeTrue();

        permissions.Should().BeEquivalentTo(Enum.GetValues<ApiPermission>());
    }

    [Fact]
    public void TryGetGroup_ShouldReturnTheFourReadPermissionsOnly_WhenTheGroupIsReadOnly()
    {
        PermissionNames.TryGetGroup("ReadOnly", out var permissions).Should().BeTrue();

        permissions.Should().BeEquivalentTo(
            [ApiPermission.ScannerRead, ApiPermission.PositionsRead, ApiPermission.HistoryRead, ApiPermission.BacktestRead]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("owner")]
    [InlineData("Admin")]
    [InlineData("Read-only")]
    public void TryGetGroup_ShouldRefuse_WhenTheGroupIsNotDefined(string? group)
    {
        PermissionNames.TryGetGroup(group, out _).Should().BeFalse();
    }
}
