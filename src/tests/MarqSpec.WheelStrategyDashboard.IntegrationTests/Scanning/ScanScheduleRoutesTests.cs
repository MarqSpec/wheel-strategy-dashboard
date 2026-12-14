using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Scanning;

// reference: REQUIREMENTS.md FR-4, §2 scanner:run (D-29);
// The schedule's routes end to end, on the running API, a throwaway migrated database and the synthetic market, with
// the schedule on: pinning its filter and pausing and resuming it need scanner:run, a scan on demand leaves the pinned
// filter alone, and the pause and the filter survive a restart of the API on the same database.
[Trait("Deployment", "None")]
[Collection(AppServerGroup.Name)]
public sealed class ScanScheduleRoutesTests : IAsyncLifetime
{
    private const string PinnedDocument = """{"version":1,"cash":250000,"maxSharePrice":400}""";

    private readonly MigratedDatabaseFixture _database = new();
    private readonly string _runnerKey = NewKey();
    private readonly string _readerKey = NewKey();

    public Task InitializeAsync() => _database.InitializeAsync();

    public Task DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task Schedule_ShouldKeepItsPauseAndPinnedFilter_WhenTheApiRestarts()
    {
        await using (var first = await StartAsync())
        {
            using var pinned = await SendAsync(first, HttpMethod.Put, "/api/scanner/schedule/filter", _runnerKey, PinnedDocument);
            pinned.StatusCode.Should().Be(HttpStatusCode.OK);
            var pin = await JsonAsync(pinned);
            pin.GetProperty("filter").GetProperty("cash").GetDecimal().Should().Be(250_000m);
            pin.GetProperty("filterPinnedAt").ValueKind.Should().Be(JsonValueKind.String);
            pin.GetProperty("nextRunAt").ValueKind.Should().Be(JsonValueKind.String, "on, with a filter, the next slot is known");

            using var paused = await SendAsync(first, HttpMethod.Post, "/api/scanner/schedule/pause", _runnerKey);
            paused.StatusCode.Should().Be(HttpStatusCode.OK);
            var pause = await JsonAsync(paused);
            pause.GetProperty("paused").GetBoolean().Should().BeTrue();
            pause.GetProperty("nextRunAt").ValueKind.Should().Be(JsonValueKind.Null, "a paused schedule has no next run");

            // A scan on demand with another filter does not change the schedule's.
            using var started = await SendAsync(first, HttpMethod.Post, "/api/scanner/runs", _runnerKey, """{"version":1,"cash":7000}""");
            started.StatusCode.Should().Be(HttpStatusCode.Accepted);
        }

        await using var second = await StartAsync();
        using var read = await SendAsync(second, HttpMethod.Get, "/api/scanner/schedule", _readerKey);
        read.StatusCode.Should().Be(HttpStatusCode.OK);
        var schedule = await JsonAsync(read);
        schedule.GetProperty("enabled").GetBoolean().Should().BeTrue();
        schedule.GetProperty("paused").GetBoolean().Should().BeTrue("the pause is stored, not held in the process");
        schedule.GetProperty("filter").GetProperty("cash").GetDecimal().Should().Be(250_000m, "a scan on demand never changes it");
        schedule.GetProperty("filter").GetProperty("maxSharePrice").GetDecimal().Should().Be(400m);
        schedule.GetProperty("nextRunAt").ValueKind.Should().Be(JsonValueKind.Null);

        using var resumed = await SendAsync(second, HttpMethod.Post, "/api/scanner/schedule/resume", _runnerKey);
        resumed.StatusCode.Should().Be(HttpStatusCode.OK);
        var resume = await JsonAsync(resumed);
        resume.GetProperty("paused").GetBoolean().Should().BeFalse();
        resume.GetProperty("nextRunAt").ValueKind.Should().Be(JsonValueKind.String);
        resume.GetProperty("filter").GetProperty("cash").GetDecimal().Should().Be(250_000m);
    }

    [Fact]
    public async Task ScheduleRoutes_ShouldNeedScannerRun_AndRefuseABrokenFilterByName()
    {
        await using var server = await StartAsync();

        using var pinAsReader = await SendAsync(server, HttpMethod.Put, "/api/scanner/schedule/filter", _readerKey, PinnedDocument);
        using var pauseAsReader = await SendAsync(server, HttpMethod.Post, "/api/scanner/schedule/pause", _readerKey);
        using var resumeAsReader = await SendAsync(server, HttpMethod.Post, "/api/scanner/schedule/resume", _readerKey);
        using var broken = await SendAsync(server, HttpMethod.Put, "/api/scanner/schedule/filter", _runnerKey, """{"version":1,"cash":-5}""");
        using var noRuleSet = await SendAsync(server, HttpMethod.Put, "/api/scanner/schedule/filter", _runnerKey,
            """{"version":1,"cash":1000,"ruleSetId":987654321}""");
        using var read = await SendAsync(server, HttpMethod.Get, "/api/scanner/schedule", _readerKey);

        pinAsReader.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        pauseAsReader.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        resumeAsReader.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        broken.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await JsonAsync(broken)).GetProperty("errors").TryGetProperty("cash", out _).Should().BeTrue();
        noRuleSet.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await JsonAsync(noRuleSet)).GetProperty("errors").TryGetProperty("ruleSetId", out _).Should().BeTrue();
        var schedule = await JsonAsync(read);
        schedule.GetProperty("paused").GetBoolean().Should().BeFalse("no refused call changed it");
        schedule.GetProperty("filter").ValueKind.Should().Be(JsonValueKind.Null, "no refused call pinned a filter");
        schedule.GetProperty("nextRunAt").ValueKind.Should().Be(JsonValueKind.Null, "with no filter pinned nothing is scheduled");
    }

    // The pin route reads its body as the scan route does (ReadFilterAsync, ScanFilterDocument): one leading UTF-8
    // byte-order mark is ignored (D-25), and a field name escaping a lone surrogate is refused as a 400 under `body`
    // with the scan route's message, leaving the pinned filter as it was.
    [Fact]
    public async Task PinFilter_ShouldIgnoreOneLeadingByteOrderMark_AsTheScanRouteDoes()
    {
        await using var server = await StartAsync();

        using var pinned = await SendBytesAsync(server, HttpMethod.Put, "/api/scanner/schedule/filter", _runnerKey,
            Encoding.UTF8.GetBytes('\uFEFF' + PinnedDocument));
        using var read = await SendAsync(server, HttpMethod.Get, "/api/scanner/schedule", _readerKey);

        pinned.StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonAsync(pinned)).GetProperty("filter").GetProperty("cash").GetDecimal().Should().Be(250_000m);
        var schedule = await JsonAsync(read);
        schedule.GetProperty("filter").GetProperty("cash").GetDecimal().Should().Be(250_000m);
        schedule.GetProperty("filter").GetProperty("maxSharePrice").GetDecimal().Should().Be(400m);
    }

    [Theory]
    [InlineData("""{"\uD800":1,"version":1,"cash":1000}""")]
    [InlineData("""{"version":1,"cash":1000,"entry":{"\uDC00":1}}""")]
    public async Task PinFilter_ShouldRefuseTheBody_WhenAFieldNameEscapesALoneSurrogate(string body)
    {
        await using var server = await StartAsync();
        using var pinned = await SendAsync(server, HttpMethod.Put, "/api/scanner/schedule/filter", _runnerKey, PinnedDocument);
        pinned.StatusCode.Should().Be(HttpStatusCode.OK);

        using var refused = await SendAsync(server, HttpMethod.Put, "/api/scanner/schedule/filter", _runnerKey, body);
        using var read = await SendAsync(server, HttpMethod.Get, "/api/scanner/schedule", _readerKey);

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        refused.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var errors = (await JsonAsync(refused)).GetProperty("errors");
        errors.EnumerateObject().Select(e => e.Name).Should().Equal("body");
        errors.GetProperty("body")[0].GetString().Should().Be("The body holds a lone surrogate (\\uD800 to \\uDFFF with no pair), which is not text.");
        (await JsonAsync(read)).GetProperty("filter").GetProperty("cash").GetDecimal().Should().Be(250_000m, "a refused pin leaves the pinned filter alone");
    }

    private async Task<AppServer> StartAsync()
    {
        var server = AppServer.Start(new Dictionary<string, string>
        {
            ["Database__ConnectionString"] = _database.ConnectionString,
            ["Scanner__ScheduleEnabled"] = "true",
            ["ScanRetention__PurgeEnabled"] = "false",
            ["ApiKeys__Keys__0__Name"] = "runner",
            ["ApiKeys__Keys__0__Key"] = _runnerKey,
            ["ApiKeys__Keys__0__Permissions__0"] = "scanner:read",
            ["ApiKeys__Keys__0__Permissions__1"] = "scanner:run",
            ["ApiKeys__Keys__1__Name"] = "reader",
            ["ApiKeys__Keys__1__Key"] = _readerKey,
            ["ApiKeys__Keys__1__Permissions__0"] = "scanner:read",
        });
        try
        {
            await server.WaitUntilReadyAsync();
            return server;
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(AppServer server, HttpMethod method, string path, string key,
        string? body = null)
    {
        using var client = new HttpClient { BaseAddress = server.BaseAddress };
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Api-Key", key);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendBytesAsync(AppServer server, HttpMethod method, string path, string key,
        byte[] body)
    {
        using var client = new HttpClient { BaseAddress = server.BaseAddress };
        using var request = new HttpRequestMessage(method, path) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-Api-Key", key);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    private static string NewKey() => $"synthetic-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24))}";
}
