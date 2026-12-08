using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Scanning;

/// <summary>
/// The running API on a throwaway migrated database and the synthetic market, with the schedule and the retention
/// purge off so only the tests start scans: one key holding <c>scanner:read</c> and <c>scanner:run</c>, one holding
/// <c>scanner:read</c> only. The purge stays off so a stored run is not deleted once the clock passes its retention.
/// </summary>
public sealed class ScannerServerFixture : IAsyncLifetime
{
    private readonly MigratedDatabaseFixture _database = new();

    /// <summary>Holds <c>scanner:read</c> and <c>scanner:run</c>.</summary>
    public string RunnerKey { get; } = NewKey();

    /// <summary>Holds <c>scanner:read</c> only.</summary>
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
            ["ScanRetention__PurgeEnabled"] = "false",
            ["ApiKeys__Keys__0__Name"] = "runner",
            ["ApiKeys__Keys__0__Key"] = RunnerKey,
            ["ApiKeys__Keys__0__Permissions__0"] = "scanner:read",
            ["ApiKeys__Keys__0__Permissions__1"] = "scanner:run",
            ["ApiKeys__Keys__1__Name"] = "reader",
            ["ApiKeys__Keys__1__Key"] = ReaderKey,
            ["ApiKeys__Keys__1__Permissions__0"] = "scanner:read",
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

// The scanner routes end to end: a scan started over HTTP runs in the background, is stored, and reads back by its
// Location and as the latest; a document the schema refuses is a 400 naming the field; starting needs scanner:run.
[Trait("Deployment", "None")]
[Collection(AppServerGroup.Name)]
public class ScannerRoutesTests(ScannerServerFixture fixture) : IClassFixture<ScannerServerFixture>
{
    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string key, string? body = null)
    {
        using var client = new HttpClient { BaseAddress = fixture.Server.BaseAddress };
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Api-Key", key);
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
    public async Task StartScan_ShouldAnswer202AndStoreARunThatEndsComplete_WhenTheDocumentIsValid()
    {
        using var started = await SendAsync(HttpMethod.Post, "/api/scanner/runs", fixture.RunnerKey, """{"version":1,"cash":1000000}""");

        started.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var run = await JsonAsync(started);
        var id = run.GetProperty("id").GetInt64();
        run.GetProperty("status").GetString().Should().Be("running");
        started.Headers.Location.Should().Be(new Uri($"/api/scanner/runs/{id}", UriKind.Relative));

        var ended = await UntilEndedAsync(started.Headers.Location!.OriginalString);
        ended.GetProperty("status").GetString().Should().Be("complete");
        ended.GetProperty("tickersRead").GetInt32().Should().Be(ended.GetProperty("universeSize").GetInt32()).And.BePositive();
        ended.GetProperty("candidates").GetArrayLength().Should().BePositive();
        var first = ended.GetProperty("candidates")[0];
        first.GetProperty("closes").GetArrayLength().Should().BePositive();
        first.GetProperty("freshness").GetString().Should().Be("simulated");

        using var latest = await SendAsync(HttpMethod.Get, "/api/scanner/runs/latest", fixture.ReaderKey);
        latest.StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonAsync(latest)).GetProperty("id").GetInt64().Should().BeGreaterThanOrEqualTo(id);
    }

    [Fact]
    public async Task StartScan_ShouldRefuseTheFieldByName_WhenTheDocumentBreaksTheSchema()
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/scanner/runs", fixture.RunnerKey, """{"version":1,"cash":-5}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await JsonAsync(response)).GetProperty("errors").TryGetProperty("cash", out _).Should().BeTrue();
    }

    // A field name escaping a lone surrogate parses as JSON but is not text; it is refused as a 400 under `body`, not a
    // 500. 
    [Theory]
    [InlineData("""{"\uD800":1,"version":1,"cash":1000}""")]
    [InlineData("""{"version":1,"cash":1000,"entry":{"\uDC00":1}}""")]
    public async Task StartScan_ShouldRefuseTheBody_WhenAFieldNameEscapesALoneSurrogate(string body)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/scanner/runs", fixture.RunnerKey, body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var errors = (await JsonAsync(response)).GetProperty("errors");
        errors.EnumerateObject().Select(e => e.Name).Should().Equal("body");
        errors.GetProperty("body")[0].GetString().Should().Be("The body holds a lone surrogate (\\uD800 to \\uDFFF with no pair), which is not text.");
    }

    // The body is UTF-8 and one leading byte-order mark is ignored, as ScanFilterDocument.Parse ignores it, so a
    // document reads the same over HTTP and from its text: with one mark it parses (refused only for the rule set it
    // names, so nothing is scanned), with two it does not, and a UTF-16 mark does not switch the encoding (D-25).
    [Theory]
    [InlineData("utf-8", 0, "ruleSetId")]
    [InlineData("utf-8", 1, "ruleSetId")]
    [InlineData("utf-8", 2, "body")]
    [InlineData("utf-16", 1, "body")]
    public async Task StartScan_ShouldIgnoreOneLeadingByteOrderMark_AsParseDoes(string encoding, int marks, string refusedField)
    {
        const string document = """{"version":1,"cash":1000,"ruleSetId":987654321}""";
        var text = new string('\uFEFF', marks) + document;
        var bytes = encoding == "utf-8" ? Encoding.UTF8.GetBytes(text) : Encoding.Unicode.GetBytes(text);
        using var client = new HttpClient { BaseAddress = fixture.Server.BaseAddress };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/scanner/runs") { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-Api-Key", fixture.RunnerKey);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await JsonAsync(response)).GetProperty("errors").EnumerateObject().Select(e => e.Name).Should().Equal(refusedField);
    }

    // A filter document is a few hundred bytes, so the route reads at most 16 KiB of body: a body of exactly 16 KiB is
    // read and checked, one byte more is refused under `body`, whether its length is declared or it comes chunked.
    [Theory]
    [InlineData(16 * 1024, false, "ruleSetId")]
    [InlineData(16 * 1024 + 1, false, "body")]
    [InlineData(16 * 1024 + 1, true, "body")]
    [InlineData(64 * 1024, true, "body")]
    public async Task StartScan_ShouldReadAtMostSixteenKibibytes_OfBody(int size, bool chunked, string refusedField)
    {
        // A valid document naming no saved rule set, padded with spaces to the size; read in full, it is refused
        // only for the rule set, so nothing is scanned.
        var document = """{"version":1,"cash":1000,"ruleSetId":987654321}""";
        var body = document.PadRight(size);
        using var client = new HttpClient { BaseAddress = fixture.Server.BaseAddress };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/scanner/runs")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Api-Key", fixture.RunnerKey);
        request.Headers.TransferEncodingChunked = chunked;

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errors = (await JsonAsync(response)).GetProperty("errors");
        errors.EnumerateObject().Select(e => e.Name).Should().Equal(refusedField);
        if (refusedField == "body")
        {
            errors.GetProperty("body")[0].GetString().Should().Be("The body is larger than a ScanFilter document can be.");
        }
    }

    [Fact]
    public async Task StartScan_ShouldRefuseTheRuleSet_WhenNoSavedRuleSetHasTheId()
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/scanner/runs", fixture.RunnerKey,
            """{"version":1,"cash":1000,"ruleSetId":987654321}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await JsonAsync(response)).GetProperty("errors").GetProperty("ruleSetId")[0].GetString()
            .Should().Be("No saved rule set has that id.");
    }

    [Fact]
    public async Task StartScan_ShouldBe403_WhenTheKeyOnlyReads()
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/scanner/runs", fixture.ReaderKey, """{"version":1,"cash":1000}""");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GetScan_ShouldBe404_WhenNoRunHasTheId()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/scanner/runs/987654321", fixture.ReaderKey);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Schedule_ShouldBeOffWithNoNextRun_WhenTheScheduleIsDisabled()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/scanner/schedule", fixture.ReaderKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var schedule = await JsonAsync(response);
        schedule.GetProperty("enabled").GetBoolean().Should().BeFalse();
        schedule.GetProperty("intervalMinutes").GetInt32().Should().Be(15);
        schedule.GetProperty("paused").GetBoolean().Should().BeFalse();
        schedule.GetProperty("nextRunAt").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task FilterSchema_ShouldServeTheScanFilterSchema_WhenAsked()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/scanner/filter-schema", fixture.ReaderKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/schema+json");
        (await JsonAsync(response)).GetProperty("title").GetString().Should().Be("ScanFilter");
    }

    private async Task<JsonElement> UntilEndedAsync(string location)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(2);
        while (true)
        {
            using var response = await SendAsync(HttpMethod.Get, location, fixture.ReaderKey);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var run = await JsonAsync(response);
            if (run.GetProperty("status").GetString() != "running")
            {
                return run;
            }

            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException($"Run {location} was still running after two minutes.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
    }
}
