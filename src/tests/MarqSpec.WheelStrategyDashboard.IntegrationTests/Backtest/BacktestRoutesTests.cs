using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Backtest;

/// <summary>
/// The running API on a throwaway migrated database and the synthetic market, with the scan schedule and the put-path
/// reader off: one key holding <c>backtest:read</c> and <c>backtest:run</c>, one holding <c>backtest:read</c> only.
/// The strike band is narrowed to 10% so a run loads a few contracts a day, not every listed one.
/// </summary>
public sealed class BacktestServerFixture : IAsyncLifetime
{
    private readonly MigratedDatabaseFixture _database = new();

    /// <summary>Holds <c>backtest:read</c> and <c>backtest:run</c>.</summary>
    public string RunnerKey { get; } = NewKey();

    /// <summary>Holds <c>backtest:read</c> only.</summary>
    public string ReaderKey { get; } = NewKey();

    /// <summary>The server under test.</summary>
    public AppServer Server { get; private set; } = null!;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        await _database.InitializeAsync();
        Server = AppServer.Start(new Dictionary<string, string>
        {
            ["Database__ConnectionString"] = _database.ConnectionString,
            ["Scanner__ScheduleEnabled"] = "false",
            ["History__ReadEnabled"] = "false",
            ["Backtest__StrikeBandPercent"] = "10",
            ["ApiKeys__Keys__0__Name"] = "runner",
            ["ApiKeys__Keys__0__Key"] = RunnerKey,
            ["ApiKeys__Keys__0__Permissions__0"] = "backtest:read",
            ["ApiKeys__Keys__0__Permissions__1"] = "backtest:run",
            ["ApiKeys__Keys__1__Name"] = "reader",
            ["ApiKeys__Keys__1__Key"] = ReaderKey,
            ["ApiKeys__Keys__1__Permissions__0"] = "backtest:read",
        });
        await Server.WaitUntilReadyAsync();
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await Server.DisposeAsync();
        await _database.DisposeAsync();
    }

    private static string NewKey() => $"synthetic-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24))}";
}

// The Backtest routes end to end: a run starts as 202 and is followed to complete with its statistics, cycles and
// equity curve; a second start while one runs is 409, and a cancel stores it cancelled; a field it breaks is a 400
// naming it, as is a body that is not a request; an id with no run is 404; starting needs backtest:run.
[Trait("Deployment", "None")]
[Collection(AppServerGroup.Name)]
public class BacktestRoutesTests(BacktestServerFixture fixture) : IClassFixture<BacktestServerFixture>
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(3);

    private const string Request =
        """{"tickers":["WHLX"],"from":"2026-06-01","to":"2026-07-31","startingCash":100000}""";

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? key, string? body = null)
    {
        using var client = new HttpClient { BaseAddress = fixture.Server.BaseAddress };
        using var request = new HttpRequestMessage(method, path);
        if (key is not null)
        {
            request.Headers.Add("X-Api-Key", key);
        }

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

    private async Task<JsonElement> StartAsync(string body)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/backtest/runs", fixture.RunnerKey, body);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var run = await JsonAsync(response);
        response.Headers.Location!.ToString().Should().Be($"/api/backtest/runs/{run.GetProperty("summary").GetProperty("id").GetInt64()}");
        return run;
    }

    // Reads the run until it has stopped.
    private async Task<JsonElement> FollowAsync(long id)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            using var response = await SendAsync(HttpMethod.Get, $"/api/backtest/runs/{id}", fixture.ReaderKey);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var run = await JsonAsync(response);
            if (run.GetProperty("summary").GetProperty("status").GetString() != "running")
            {
                return run;
            }

            run.GetProperty("progress").ValueKind.Should().Be(JsonValueKind.Object, "a running backtest shows how far it has got");
            watch.Elapsed.Should().BeLessThan(RunTimeout, "the run should stop well within the timeout");
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
    }

    private static string[] Refused(JsonElement problem) =>
        [.. problem.GetProperty("errors").EnumerateObject().Select(e => e.Name)];

    [Fact]
    public async Task StartBacktest_ShouldRunToCompleteWithItsStatisticsCyclesAndEquity_AndListIt()
    {
        var started = await StartAsync(Request);

        started.GetProperty("summary").GetProperty("status").GetString().Should().Be("running");
        started.GetProperty("progress").GetProperty("step").GetString().Should().Be("loading");
        var id = started.GetProperty("summary").GetProperty("id").GetInt64();

        var run = await FollowAsync(id);

        var summary = run.GetProperty("summary");
        summary.GetProperty("status").GetString().Should().Be("complete", summary.GetProperty("stopReason").ToString());
        summary.GetProperty("tickers").EnumerateArray().Select(t => t.GetString()).Should().Equal("WHLX");
        var statistics = summary.GetProperty("statistics");
        statistics.GetProperty("tradingDays").GetInt32().Should().BePositive();
        statistics.GetProperty("cycleCount").GetInt32().Should().BePositive("the default rules sell a put on WHLX in two months");
        run.GetProperty("equity").GetArrayLength().Should().Be(statistics.GetProperty("tradingDays").GetInt32());
        run.GetProperty("cycles").GetArrayLength().Should().Be(statistics.GetProperty("cycleCount").GetInt32());
        run.GetProperty("progress").ValueKind.Should().Be(JsonValueKind.Null);
        run.GetProperty("thinBelow").GetInt32().Should().Be(20);
        run.GetProperty("data").GetProperty("strikeBandPercent").GetDecimal().Should().Be(10m);
        run.GetProperty("assumptions").EnumerateArray().Select(a => a.GetString())
            .Should().Contain(a => a!.StartsWith("Today's session is not used", StringComparison.Ordinal));

        using var list = await SendAsync(HttpMethod.Get, "/api/backtest/runs?limit=5", fixture.ReaderKey);
        list.StatusCode.Should().Be(HttpStatusCode.OK);
        var first = (await JsonAsync(list)).EnumerateArray().First(r => r.GetProperty("id").GetInt64() == id);
        first.GetProperty("statistics").GetProperty("tradingDays").GetInt32().Should().Be(statistics.GetProperty("tradingDays").GetInt32());
        first.TryGetProperty("cycles", out _).Should().BeFalse("the list leaves each run's cycles and equity out");

        using var late = await SendAsync(HttpMethod.Post, $"/api/backtest/runs/{id}/cancel", fixture.RunnerKey);
        late.StatusCode.Should().Be(HttpStatusCode.Conflict, "a complete run is not running");
    }

    [Fact]
    public async Task StartBacktest_ShouldRefuseASecondRun_AndCancelTheFirst_WhenOneIsRunning()
    {
        // Eight tickers over nearly three years: loading alone outlasts the two requests that follow by far.
        var started = await StartAsync(
            """{"tickers":["ACME","GLBX","INIT","STRK","TYRL","UMBR","WAYN","WHLX"],"from":"2023-12-04","to":"2026-11-27","startingCash":500000}""");
        var id = started.GetProperty("summary").GetProperty("id").GetInt64();

        using var second = await SendAsync(HttpMethod.Post, "/api/backtest/runs", fixture.RunnerKey, Request);
        using var cancel = await SendAsync(HttpMethod.Post, $"/api/backtest/runs/{id}/cancel", fixture.RunnerKey);

        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        cancel.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var run = await FollowAsync(id);
        run.GetProperty("summary").GetProperty("status").GetString().Should().Be("cancelled");
        run.GetProperty("summary").GetProperty("statistics").ValueKind.Should().Be(JsonValueKind.Null, "a cancelled run keeps no partial result");
        run.GetProperty("cycles").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task StartBacktest_ShouldRefuseEachFieldByName_WhenItBreaksOne()
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/backtest/runs", fixture.RunnerKey,
            """{"tickers":[],"from":"2026-06-01","to":"2026-05-01","startingCash":0,"spreadFraction":0.9,"commissionPerContract":-1,"ruleSetId":999999}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Refused(await JsonAsync(response)).Should().BeEquivalentTo(
            "tickers", "to", "startingCash", "spreadFraction", "commissionPerContract", "ruleSetId");
    }

    [Fact]
    public async Task StartBacktest_ShouldRefuseTheLastDate_WhenItIsAfterToday()
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/backtest/runs", fixture.RunnerKey,
            """{"tickers":["WHLX"],"from":"2026-01-02","to":"2099-01-02","startingCash":100000}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Refused(await JsonAsync(response)).Should().Equal("to");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public async Task StartBacktest_ShouldRefuseTheBody_WhenItIsNotARequest(string body)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/backtest/runs", fixture.RunnerKey, body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Refused(await JsonAsync(response)).Should().Equal("body");
    }

    // One leading byte-order mark is ignored and the body is read as UTF-8 only: with one mark the request parses (and is
    // refused only for its `to`, so nothing runs), with two it does not, and a UTF-16 mark does not switch the
    // encoding (D-25). 
    [Theory]
    [InlineData("utf-8", 1, "to")]
    [InlineData("utf-8", 2, "body")]
    [InlineData("utf-16", 1, "body")]
    public async Task StartBacktest_ShouldIgnoreOneLeadingByteOrderMark_AndReadOnlyUtf8(string encoding, int marks, string refusedField)
    {
        var text = new string('\uFEFF', marks) + """{"tickers":["WHLX"],"from":"2026-01-02","to":"2099-01-02","startingCash":100000}""";
        var bytes = encoding == "utf-8" ? Encoding.UTF8.GetBytes(text) : Encoding.Unicode.GetBytes(text);
        using var client = new HttpClient { BaseAddress = fixture.Server.BaseAddress };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/backtest/runs") { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-Api-Key", fixture.RunnerKey);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Refused(await JsonAsync(response)).Should().Equal(refusedField);
    }

    [Fact]
    public async Task StartBacktest_ShouldRefuseTheBody_WhenItIsOver16KiB()
    {
        var body = $$"""{"tickers":["WHLX"],"from":"2026-06-01","to":"2026-07-31","startingCash":100000,"pad":"{{new string('x', 16 * 1024)}}"}""";

        using var response = await SendAsync(HttpMethod.Post, "/api/backtest/runs", fixture.RunnerKey, body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Refused(await JsonAsync(response)).Should().Equal("body");
    }

    [Fact]
    public async Task ListBacktests_ShouldRefuseTheLimitByName_WhenItIsOutOfRange()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/backtest/runs?limit=0", fixture.ReaderKey);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Refused(await JsonAsync(response)).Should().Equal("limit");
    }

    [Theory]
    [InlineData("GET", "/api/backtest/runs/999999")]
    [InlineData("POST", "/api/backtest/runs/999999/cancel")]
    public async Task Routes_ShouldAnswer404_WhenNoRunHasTheId(string method, string path)
    {
        using var response = await SendAsync(new HttpMethod(method), path, fixture.RunnerKey);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task StartBacktest_ShouldBeForbidden_WhenTheKeyCannotRunBacktests()
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/backtest/runs", fixture.ReaderKey, Request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ListBacktests_ShouldBeUnauthorized_WhenThereIsNoKey()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/backtest/runs", key: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
