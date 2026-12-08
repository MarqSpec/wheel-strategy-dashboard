using System.Net;
using System.Security.Cryptography;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Auth;

// reference: REQUIREMENTS.md §2 (permission groups), FR-26;
/// <summary>The running API with a synthetic key issued from the ReadOnly group and one from the Owner group.</summary>
public sealed class GroupKeysServerFixture : IAsyncLifetime
{
    /// <summary>Issued from the ReadOnly group.</summary>
    public string ReadOnlyKey { get; } = NewKey();

    /// <summary>Issued from the Owner group: every permission, rules:write included.</summary>
    public string OwnerKey { get; } = NewKey();

    /// <summary>The server under test.</summary>
    public AppServer Server { get; private set; } = null!;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        Server = AppServer.Start(new Dictionary<string, string>
        {
            ["ApiKeys__Keys__0__Name"] = "read-only",
            ["ApiKeys__Keys__0__Key"] = ReadOnlyKey,
            ["ApiKeys__Keys__0__Group"] = "ReadOnly",
            ["ApiKeys__Keys__1__Name"] = "owner",
            ["ApiKeys__Keys__1__Key"] = OwnerKey,
            ["ApiKeys__Keys__1__Group"] = "Owner",
        });
        await Server.WaitUntilReadyAsync();
    }

    /// <inheritdoc />
    public async Task DisposeAsync() => await Server.DisposeAsync();

    private static string NewKey() => $"synthetic-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24))}";
}

// The permission check runs before any route touches the database, so these need none.
[Trait("Deployment", "None")]
[Collection(AppServerGroup.Name)]
public class ReadOnlyKeyTests(GroupKeysServerFixture fixture) : IClassFixture<GroupKeysServerFixture>
{
    private async Task<HttpResponseMessage> SendAsync(string method, string path, string key)
    {
        using var client = new HttpClient { BaseAddress = fixture.Server.BaseAddress };
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Add("X-Api-Key", key);
        if (method != "GET")
        {
            request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request);
    }

    // Every write route the API maps; the unit tier finds them from the host's endpoints (ReadOnlyGroupHostTests).
    [Theory]
    [InlineData("POST", "/api/rules/")]
    [InlineData("POST", "/api/rules/1/versions")]
    [InlineData("POST", "/api/rules/1/archive")]
    [InlineData("POST", "/api/positions/cycles")]
    [InlineData("POST", "/api/positions/cycles/1/legs")]
    [InlineData("PUT", "/api/positions/cycles/1/legs/1")]
    [InlineData("POST", "/api/positions/cycles/1/legs/1/void")]
    [InlineData("POST", "/api/positions/cycles/1/legs/1/restore")]
    [InlineData("POST", "/api/positions/cycles/1/void")]
    [InlineData("POST", "/api/positions/cycles/1/restore")]
    [InlineData("PUT", "/api/positions/cycles/1/scan-candidate")]
    [InlineData("POST", "/api/scanner/runs")]
    [InlineData("POST", "/api/backtest/runs")]
    [InlineData("POST", "/api/backtest/runs/1/cancel")]
    public async Task Write_ShouldReturn403_WhenTheKeyIsIssuedFromTheReadOnlyGroup(string method, string path)
    {
        using var response = await SendAsync(method, path, fixture.ReadOnlyKey);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Delete_ShouldFindNoRoute_WhenEvenAnOwnerKeyAsksToDeleteARuleSet()
    {
        using var response = await SendAsync("DELETE", "/api/rules/1", fixture.OwnerKey);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
    }
}
