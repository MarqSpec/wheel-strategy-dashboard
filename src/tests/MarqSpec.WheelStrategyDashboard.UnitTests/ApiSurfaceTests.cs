using System.Reflection;
using System.Text.RegularExpressions;
using MarqSpec.WheelStrategyDashboard.Api.Auth;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.WheelStrategyDashboard.UnitTests;

// D-8 and FR-18: no route or permission of the API places, changes or cancels an order. A critical path
// (CONVENTIONS.md §8.0); ProviderSurfaceTests holds the provider's side.
// Host-booting (CONVENTIONS.md §8.1): the route table exists only in the composition. In-process TestServer:
// no network, no database, nothing written; in Development the migrator is swapped for one that does nothing.
public partial class ApiSurfaceTests
{
    private static readonly Dictionary<string, string?> OneKey = new()
    {
        ["ApiKeys:Keys:0:Name"] = "owner",
        ["ApiKeys:Keys:0:Key"] = SyntheticKeys.Of("owner-key", "abcdef01234"),
        ["ApiKeys:Keys:0:Group"] = "Owner",
    };

    private static WebApplicationFactory<Program> Factory(string environment) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            foreach (var (name, value) in OneKey)
            {
                b.UseSetting(name, value);
            }

            b.ConfigureTestServices(services =>
                services.ConfigureDbContext<WheelDbContext>(o => o.ReplaceService<IMigrator, NoMigrator>()));
        });

    /// <summary>Every name an endpoint is known by: its route, its name, its display name, its handler and its policies.</summary>
    private static List<string> EndpointNames(string environment)
    {
        using var factory = Factory(environment);
        using var client = factory.CreateClient();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .ToList();

        return endpoints
            .SelectMany(e => new[]
                {
                    e.RoutePattern.RawText,
                    e.DisplayName,
                    e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName,
                    e.Metadata.GetMetadata<MethodInfo>()?.Name,
                }
                .Concat(e.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy))
                .Concat(e.Metadata.GetOrderedMetadata<ITagsMetadata>().SelectMany(t => t.Tags)))
            .OfType<string>()
            .ToList();
    }

    // The routes are read from the running composition, in Production and in Development, where OpenAPI is mapped too.
    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public void Endpoints_ShouldNameNoOrderOperation_WhenEveryMappedRouteIsListed(string environment)
    {
        var names = EndpointNames(environment);

        // A check that reports absence first proves it read the routes (CONVENTIONS.md §8.4).
        names.Should().Contain(["/api/positions/cycles", "/api/backtest/runs/{runId:long}/cancel", "RecordLeg"]);
        names.Should().NotContain(name => OrderShaped().IsMatch(name));
    }

    [Fact]
    public void Permissions_ShouldNameNoOrderOperation_WhenEveryPermissionIsListed()
    {
        var names = Enum.GetValues<ApiPermission>()
            .SelectMany(p => new[] { p.ToString(), p.ToWireName() })
            .ToList();

        names.Should().Contain(["PositionsWrite", "positions:write", "BacktestRun", "backtest:run"]);
        names.Should().NotContain(name => OrderShaped().IsMatch(name));
    }

    // The pattern itself is a guard (§8.4): each seeded order-shaped name is caught, and every name the API uses today
    // passes. A backtest run is cancelled and a cycle closed, so "cancel" and "close" alone are not order words.
    [Theory]
    [InlineData("/api/orders")]
    [InlineData("/api/positions/cycles/{cycleId:long}/order")]
    [InlineData("PlaceOrder")]
    [InlineData("orders:write")]
    [InlineData("trades:read")]
    [InlineData("Trading")]
    [InlineData("/api/positions/cycles/{cycleId:long}/sell")]
    [InlineData("BuyToClose")]
    [InlineData("ExerciseOption")]
    [InlineData("LiquidatePosition")]
    [InlineData("ExecuteRoll")]
    [InlineData("/api/broker/accounts")]
    public void OrderShaped_ShouldMatch_WhenTheNameIsAnOrderOperation(string name)
    {
        OrderShaped().IsMatch(name).Should().BeTrue();
    }

    [Theory]
    [InlineData("/api/positions/cycles/{cycleId:long}/legs/{legId:long}/void")]
    [InlineData("/api/backtest/runs/{runId:long}/cancel")]
    [InlineData("CancelBacktest")]
    [InlineData("RecordLeg")]
    [InlineData("LinkScanCandidate")]
    [InlineData("positions:write")]
    [InlineData("scanner:run")]
    [InlineData("HTTP: POST /api/scanner/runs")]
    public void OrderShaped_ShouldNotMatch_WhenTheNameIsOneTheApiUses(string name)
    {
        OrderShaped().IsMatch(name).Should().BeFalse();
    }

    /// <summary>An order noun or a trading verb, in any case, anywhere in a name.</summary>
    [GeneratedRegex("order|trad(e|ing)|buy|sell|exercis|liquidat|execut|broker", RegexOptions.IgnoreCase)]
    private static partial Regex OrderShaped();

    /// <summary>A migrator that touches no database: the unit tier hosts the API in Development without one.</summary>
    private sealed class NoMigrator : IMigrator
    {
        public void Migrate(string? targetMigration = null)
        {
        }

        public Task MigrateAsync(string? targetMigration = null, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public string GenerateScript(
            string? fromMigration = null,
            string? toMigration = null,
            MigrationsSqlGenerationOptions options = MigrationsSqlGenerationOptions.Default) =>
            throw new NotSupportedException("The unit tier generates no migration script.");

        public bool HasPendingModelChanges() => false;
    }
}
