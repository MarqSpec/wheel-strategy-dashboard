using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Auth;

/// <summary>
/// The running API with three synthetic keys made for this run: one holding <c>scanner:read</c>, one holding only
/// <c>positions:write</c> and one holding only <c>metrics:read</c>, as Prometheus's would (D-24). Logging is at Trace, the most the host can write, for the log scan.
/// </summary>
public sealed class KeyedServerFixture : IAsyncLifetime
{
    /// <summary>Holds <c>scanner:read</c>.</summary>
    public string ReaderKey { get; } = NewKey();

    /// <summary>Holds <c>positions:write</c> only.</summary>
    public string WriterKey { get; } = NewKey();

    /// <summary>Holds <c>metrics:read</c> only.</summary>
    public string MetricsKey { get; } = NewKey();

    /// <summary>Configured nowhere.</summary>
    public string UnknownKey { get; } = NewKey();

    /// <summary>The server under test.</summary>
    public AppServer Server { get; private set; } = null!;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        Server = AppServer.Start(new Dictionary<string, string>
        {
            ["ApiKeys__Keys__0__Name"] = "reader",
            ["ApiKeys__Keys__0__Key"] = ReaderKey,
            ["ApiKeys__Keys__0__Permissions__0"] = "scanner:read",
            ["ApiKeys__Keys__1__Name"] = "writer",
            ["ApiKeys__Keys__1__Key"] = WriterKey,
            ["ApiKeys__Keys__1__Permissions__0"] = "positions:write",
            ["ApiKeys__Keys__2__Name"] = "prometheus",
            ["ApiKeys__Keys__2__Key"] = MetricsKey,
            ["ApiKeys__Keys__2__Permissions__0"] = "metrics:read",
            // A console-provider rule outranks appsettings.json's "Microsoft.AspNetCore": "Warning" for every
            // category. A variable named for that category would carry a dot, and /bin/sh (dash) drops such a
            // variable before the child starts, so the scan would read Warning-level output on Linux.
            ["Logging__Console__LogLevel__Default"] = "Trace",
            ["Logging__LogLevel__Default"] = "Trace",
        });
        await Server.WaitUntilReadyAsync();
    }

    /// <inheritdoc />
    public async Task DisposeAsync() => await Server.DisposeAsync();

    private static string NewKey() => $"synthetic-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24))}";
}

[Trait("Deployment", "None")]
[Collection(AppServerGroup.Name)]
public class ApiKeyAuthTests(KeyedServerFixture fixture) : IClassFixture<KeyedServerFixture>
{
    // The filter schema is a scanner:read route that needs no database.
    private const string ScannerReadRoute = "/api/scanner/filter-schema";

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

    [Fact]
    public async Task Get_ShouldReturn401_WhenNoKeyIsPresented()
    {
        using var response = await GetAsync(ScannerReadRoute, key: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Get_ShouldReturn401_WhenTheKeyIsUnknown()
    {
        using var response = await GetAsync(ScannerReadRoute, fixture.UnknownKey);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // Neither refusal says which keys exist: an unknown key reads exactly as a missing one.
    [Fact]
    public async Task Get_ShouldAnswerAnUnknownKeyExactlyAsAMissingOne_WhenTheKeyIsUnknown()
    {
        using var missing = await GetAsync(ScannerReadRoute, key: null);
        using var unknown = await GetAsync(ScannerReadRoute, fixture.UnknownKey);

        unknown.StatusCode.Should().Be(missing.StatusCode);
        (await unknown.Content.ReadAsStringAsync()).Should().Be(await missing.Content.ReadAsStringAsync());
    }

    // The adversarial case: a valid key reaching for a permission it does not hold.
    [Fact]
    public async Task Get_ShouldReturn403_WhenTheKeyLacksTheRoutesPermission()
    {
        using var response = await GetAsync(ScannerReadRoute, fixture.WriterKey);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("ScanFilter", "a refusal leaks no route data");
    }

    [Fact]
    public async Task Get_ShouldReturn200_WhenTheKeyHoldsTheRoutesPermission()
    {
        using var response = await GetAsync(ScannerReadRoute, fixture.ReaderKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // D-24: /metrics needs a key holding metrics:read (NFR-1), as Prometheus's scrape presents.
    [Fact]
    public async Task Get_ShouldReturn401_WhenTheRouteIsMetricsAndNoKeyIsPresented()
    {
        using var response = await GetAsync("/metrics", key: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Get_ShouldReturn403_WhenTheRouteIsMetricsAndTheKeyLacksMetricsRead()
    {
        using var response = await GetAsync("/metrics", fixture.ReaderKey);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("# TYPE", "a refusal leaks no metric");
    }

    [Fact]
    public async Task Get_ShouldReturn200_WhenTheRouteIsMetricsAndTheKeyHoldsMetricsRead()
    {
        using var response = await GetAsync("/metrics", fixture.MetricsKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("# TYPE");
    }

    // NFR-2: no key, plain or hashed, in the process's diagnostic output or its metrics, after every outcome.
    [Fact]
    public async Task Output_ShouldHoldNoKeyMaterial_WhenEveryOutcomeHasBeenServed()
    {
        var probe = $"probe-{Guid.NewGuid():N}";
        (await GetAsync(ScannerReadRoute, key: null)).Dispose();
        (await GetAsync(ScannerReadRoute, fixture.UnknownKey)).Dispose();
        (await GetAsync(ScannerReadRoute, fixture.WriterKey)).Dispose();
        (await GetAsync(ScannerReadRoute, fixture.ReaderKey)).Dispose();
        (await GetAsync(ScannerReadRoute, fixture.MetricsKey)).Dispose();
        (await GetAsync($"{ScannerReadRoute}?{probe}", fixture.ReaderKey)).Dispose();

        // The scan must first prove it reads the requests' own log lines and metrics, or an empty output passes.
        await fixture.Server.WaitForLineAsync("Request finished", probe);
        var output = fixture.Server.Output;
        var metricsText = await MetricsWithAsync("/api/scanner/filter-schema");

        foreach (var material in KeyMaterial(fixture.ReaderKey, fixture.WriterKey, fixture.MetricsKey, fixture.UnknownKey))
        {
            output.Should().NotContain(material);
            metricsText.Should().NotContain(material);
        }
    }

    // The exporter caches a scrape briefly, so the requests above can take a moment to appear.
    private async Task<string> MetricsWithAsync(string route)
    {
        var text = "";
        for (var attempt = 0; attempt < 20; attempt++)
        {
            using var metrics = await GetAsync("/metrics", fixture.MetricsKey);
            text = await metrics.Content.ReadAsStringAsync();
            if (text.Contains($"http_route=\"{route}\"", StringComparison.Ordinal))
            {
                return text;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }

        throw new TimeoutException($"/metrics never showed {route}:\n{text}");
    }

    private static IEnumerable<string> KeyMaterial(params string[] keys) => keys.SelectMany(key =>
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return new[]
        {
            key,
            key[^16..],
            Convert.ToHexStringLower(hash),
            Convert.ToHexString(hash),
            Convert.ToBase64String(hash),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(key)),
        };
    });
}
