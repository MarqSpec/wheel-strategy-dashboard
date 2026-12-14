using System.Text.Json;
using MarqSpec.WheelStrategyDashboard.Api.Scanner;
using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Json;

/// <summary>
/// The composition in <c>Program.cs</c>: the HTTP JSON options every route writes with, source-generated contracts
/// included, write timestamps in UTC ending in <c>Z</c>. A route's own response body is checked in
/// <c>PositionsEndpointsHostTests</c>.
/// </summary>
public sealed class UtcTimestampsHostTests
{
    private static readonly string OwnerKey = SyntheticKeys.Of("owner-key", "abcdef012");

    private static readonly DateTimeOffset NewYork = new(2026, 12, 8, 10, 15, 0, TimeSpan.FromHours(-5));

    [Fact]
    public void HttpJsonOptions_ShouldWriteZOnTheScannerAndBacktestContracts_WhenTheApiStarts()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ApiKeys:Keys:0:Name", "owner");
            builder.UseSetting("ApiKeys:Keys:0:Key", OwnerKey);
            builder.UseSetting("ApiKeys:Keys:0:Group", "Owner");
            builder.UseSetting("Database:ConnectionString", "Host=127.0.0.1;Port=1;Database=none;Username=none;Timeout=1");
            builder.UseSetting("ScanRetention:PurgeEnabled", "false");
            builder.UseSetting("Scanner:ScheduleEnabled", "false");
            builder.UseSetting("History:ReadEnabled", "false");
        });
        var options = factory.Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;

        JsonSerializer.Serialize(new ScanScheduleView(true, 15, false, null, NewYork, NewYork, false), options)
            .Should().Contain("\"nextRunAt\":\"2026-12-08T15:15:00Z\"").And.Contain("\"filterPinnedAt\":\"2026-12-08T15:15:00Z\"");
        IReadOnlyList<BacktestRunSummary> runs =
        [
            new(1, NewYork, null, RunStatus.Running, null, 1, "Default", ["SYN"], new DateOnly(2026, 1, 2), new DateOnly(2026, 6, 30), 10_000m, null, null),
        ];
        JsonSerializer.Serialize(runs, options)
            .Should().Contain("\"startedAt\":\"2026-12-08T15:15:00Z\"").And.Contain("\"completedAt\":null")
            .And.Contain("\"from\":\"2026-01-02\"");
    }
}
