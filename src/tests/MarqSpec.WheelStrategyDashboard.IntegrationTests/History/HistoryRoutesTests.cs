using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.History;

/// <summary>
/// The running API on a throwaway migrated database and the synthetic market, with the scan schedule, the put-path
/// reader and the retention purge off: one key holding <c>history:read</c>, one holding <c>scanner:read</c> only.
/// One stored scan shows a synthetic ticker, so the measures have a ticker to list and nothing yet to follow. The
/// purge stays off so a later clock cannot delete that seed (it is dated 2026-11-30).
/// </summary>
public sealed class HistoryServerFixture : IAsyncLifetime
{
    private readonly MigratedDatabaseFixture _database = new();

    /// <summary>Holds <c>history:read</c>.</summary>
    public string HistoryKey { get; } = NewKey();

    /// <summary>Holds <c>scanner:read</c> only.</summary>
    public string ScannerKey { get; } = NewKey();

    /// <summary>The server under test.</summary>
    public AppServer Server { get; private set; } = null!;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        await _database.InitializeAsync();
        var run = Seed.ScanRun(Seed.RuleSet(), Seed.Now.AddMinutes(-3));
        run.Candidates.Add(Seed.Candidate("GLBX"));
        await using (var write = _database.NewContext())
        {
            write.Add(run);
            await write.SaveChangesAsync();
        }

        Server = AppServer.Start(new Dictionary<string, string>
        {
            ["Database__ConnectionString"] = _database.ConnectionString,
            ["Scanner__ScheduleEnabled"] = "false",
            ["History__ReadEnabled"] = "false",
            ["ScanRetention__PurgeEnabled"] = "false",
            ["ApiKeys__Keys__0__Name"] = "history",
            ["ApiKeys__Keys__0__Key"] = HistoryKey,
            ["ApiKeys__Keys__0__Permissions__0"] = "history:read",
            ["ApiKeys__Keys__1__Name"] = "scanner",
            ["ApiKeys__Keys__1__Key"] = ScannerKey,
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

// The History route end to end: the measures read back with their sample sizes and thin flags, a bad ticker or a range
// that ends before it starts is a 400 naming the field, and reading needs history:read.
[Trait("Deployment", "None")]
[Collection(AppServerGroup.Name)]
public class HistoryRoutesTests(HistoryServerFixture fixture) : IClassFixture<HistoryServerFixture>
{
    private async Task<HttpResponseMessage> GetAsync(string path, string? key)
    {
        using var client = new HttpClient { BaseAddress = fixture.Server.BaseAddress };
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (key is not null)
        {
            request.Headers.Add("X-Api-Key", key);
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    [Fact]
    public async Task GetHistory_ShouldAnswerEveryMeasureWithItsSampleSizeAndThinFlag()
    {
        using var response = await GetAsync("/api/history/", fixture.HistoryKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var view = await JsonAsync(response);
        view.GetProperty("thinBelow").GetInt32().Should().Be(20);
        view.GetProperty("tickers").EnumerateArray().Select(t => t.GetString()).Should().Contain("GLBX");
        view.GetProperty("ticker").ValueKind.Should().Be(JsonValueKind.Null);
        foreach (var measure in new[] { "projectedVsRealized", "assignment", "picks", "cutoffs" })
        {
            view.GetProperty(measure).GetProperty("sampleSize").GetInt32().Should().Be(0, measure);
            view.GetProperty(measure).GetProperty("thin").GetBoolean().Should().BeTrue(measure);
        }

        var picks = view.GetProperty("picks");
        picks.GetProperty("candidates").GetInt32().Should().Be(1);
        picks.GetProperty("notYetFollowed").GetInt32().Should().Be(1);
        picks.GetProperty("outcomes")[0].GetProperty("outcome").GetString().Should().Be("expiredWorthless");
        view.GetProperty("cutoffs").GetProperty("cutoffs")[0].GetProperty("kind").GetString().Should().Be("profitTake");
    }

    [Fact]
    public async Task GetHistory_ShouldMeasureOneTicker_WhenOneIsNamed()
    {
        using var response = await GetAsync("/api/history/?ticker=ACME&from=2026-01-01&to=2026-12-31", fixture.HistoryKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var view = await JsonAsync(response);
        view.GetProperty("ticker").GetString().Should().Be("ACME");
        view.GetProperty("from").GetString().Should().Be("2026-01-01");
        view.GetProperty("picks").GetProperty("candidates").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task GetHistory_ShouldMeasureOneTicker_WhenItIsSentInLowerCase()
    {
        using var response = await GetAsync("/api/history/?ticker=glbx", fixture.HistoryKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var view = await JsonAsync(response);
        view.GetProperty("ticker").GetString().Should().Be("GLBX");
        view.GetProperty("picks").GetProperty("candidates").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task GetHistory_ShouldMeasureOneDay_WhenFromAndToAreTheSameDate()
    {
        using var response = await GetAsync("/api/history/?from=2026-06-01&to=2026-06-01", fixture.HistoryKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var view = await JsonAsync(response);
        view.GetProperty("from").GetString().Should().Be("2026-06-01");
        view.GetProperty("to").GetString().Should().Be("2026-06-01");
    }

    [Fact]
    public async Task GetHistory_ShouldRefuseTheRangeByName_WhenToIsBeforeFrom()
    {
        using var response = await GetAsync("/api/history/?from=2026-06-01&to=2026-05-01", fixture.HistoryKey);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await JsonAsync(response)).GetProperty("errors").TryGetProperty("to", out _).Should().BeTrue();
    }

    [Fact]
    public async Task GetHistory_ShouldRefuseTheTickerByName_WhenItIsNotATicker()
    {
        using var response = await GetAsync("/api/history/?ticker=not%20a%20ticker", fixture.HistoryKey);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await JsonAsync(response)).GetProperty("errors").TryGetProperty("ticker", out _).Should().BeTrue();
    }

    [Fact]
    public async Task GetHistory_ShouldBe403_WhenTheKeyHasNoHistoryPermission()
    {
        using var response = await GetAsync("/api/history/", fixture.ScannerKey);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GetHistory_ShouldBe401_WhenNoKeyIsSent()
    {
        using var response = await GetAsync("/api/history/", null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
