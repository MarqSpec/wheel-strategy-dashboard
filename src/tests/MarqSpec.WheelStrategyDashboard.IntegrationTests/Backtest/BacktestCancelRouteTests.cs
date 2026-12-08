using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MarqSpec.WheelStrategyDashboard.Api.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Backtest;

// The cancel route while a run stores how it ended: the API in process on a migrated Postgres and the synthetic market,
// with the run's final save held, so the cancel lands in it. The route answers 409 with the finishing detail the
// dashboard reads, and the run then ends complete, as the save stores it. BacktestCancelSaveTests covers the
// coordinator's outcome; this pins how the route maps it.
[Trait("Deployment", "None")]
public sealed class BacktestCancelRouteTests(MigratedDatabaseFixture database) : IClassFixture<MigratedDatabaseFixture>
{
    private static readonly TimeSpan Wait = TimeSpan.FromMinutes(3);

    private static readonly string Key = $"synthetic-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24))}";

    private const string Request =
        """{"tickers":["RTEX"],"from":"2026-01-05","to":"2026-03-31","startingCash":1000000}""";

    private WebApplicationFactory<Program> Factory(FinalSaveHold hold)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = database.ConnectionString,
            ["Scanner:ScheduleEnabled"] = "false",
            ["History:ReadEnabled"] = "false",
            ["Backtest:StrikeBandPercent"] = "10",
            ["ApiKeys:Keys:0:Name"] = "runner",
            ["ApiKeys:Keys:0:Key"] = Key,
            ["ApiKeys:Keys:0:Permissions:0"] = "backtest:read",
            ["ApiKeys:Keys:0:Permissions:1"] = "backtest:run",
        };
        return new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            foreach (var (name, value) in settings)
            {
                b.UseSetting(name, value);
            }

            // Added last, so these win over the test process's own Database__ConnectionString.
            b.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
            b.ConfigureTestServices(services =>
                services.ConfigureDbContext<WheelDbContext>(options => options.AddInterceptors(hold.Interceptors())));
        });
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Api-Key", Key);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    [Fact]
    public async Task CancelBacktest_ShouldAnswer409WithTheFinishingDetail_AndTheRunEndComplete_WhenTheFinalSaveHasStarted()
    {
        var hold = new FinalSaveHold(HoldAt.BeforeSave, RunStatus.Complete);
        await using var factory = Factory(hold);
        using var client = factory.CreateClient();

        using var started = await SendAsync(client, HttpMethod.Post, "/api/backtest/runs", Request);
        started.StatusCode.Should().Be(HttpStatusCode.Accepted, await started.Content.ReadAsStringAsync());
        var id = (await JsonAsync(started)).GetProperty("summary").GetProperty("id").GetInt64();
        await hold.Reached.Task.WaitAsync(Wait);

        using var cancel = await SendAsync(client, HttpMethod.Post, $"/api/backtest/runs/{id}/cancel");
        var problem = await JsonAsync(cancel);
        hold.Release.SetResult();

        cancel.StatusCode.Should().Be(HttpStatusCode.Conflict, "a cancel once the run has started to store how it ended is refused");
        problem.GetProperty("detail").GetString().Should().Be(BacktestEndpoints.FinishingConflict)
            .And.StartWith("Conflict: that backtest is already finishing", "the dashboard matches on these opening words");

        var watch = Stopwatch.StartNew();
        string? status;
        do
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200));
            using var read = await SendAsync(client, HttpMethod.Get, $"/api/backtest/runs/{id}");
            status = (await JsonAsync(read)).GetProperty("summary").GetProperty("status").GetString();
            watch.Elapsed.Should().BeLessThan(Wait, "the released save should end the run well within the timeout");
        }
        while (status == "running");

        status.Should().Be("complete", "a refused cancel leaves the run to end as its save stores it");
    }
}
