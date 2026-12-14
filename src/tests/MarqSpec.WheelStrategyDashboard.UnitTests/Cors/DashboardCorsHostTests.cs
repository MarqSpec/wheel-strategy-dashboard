using System.Net;
using FluentAssertions;
using MarqSpec.WheelStrategyDashboard.Api.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Cors;

// Host-booting (CONVENTIONS.md §8.1), in Production so no migration runs: the dashboard calls the API from its own origin (D-16), so the
// browser's preflight must pass before any key is checked, and only the configured origins may call.
public class DashboardCorsHostTests
{
    private const string Dashboard = "http://127.0.0.1:5173";
    private const string Elsewhere = "http://127.0.0.1:9999";
    private static readonly string Key = SyntheticKeys.Of("reader-key", "abcdef012");
    private static readonly string WriterKey = SyntheticKeys.Of("writer-key", "abcdef012");

    private static WebApplicationFactory<Program> Factory(params string[] origins) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("ApiKeys:Keys:0:Name", "reader");
            b.UseSetting("ApiKeys:Keys:0:Key", Key);
            b.UseSetting("ApiKeys:Keys:0:Permissions:0", "scanner:read");
            b.UseSetting("ApiKeys:Keys:1:Name", "writer");
            b.UseSetting("ApiKeys:Keys:1:Key", WriterKey);
            b.UseSetting("ApiKeys:Keys:1:Permissions:0", "positions:write");
            for (var i = 0; i < origins.Length; i++)
            {
                b.UseSetting($"Cors:AllowedOrigins:{i}", origins[i]);
            }
        });

    private static HttpRequestMessage Preflight(string origin, string method = "GET", string headers = "x-api-key")
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/scanner/filter-schema");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", method);
        request.Headers.Add("Access-Control-Request-Headers", headers);
        return request;
    }

    // The tab reads with GET and writes legs with POST and PUT, each with the key and a JSON body.
    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    [InlineData("PUT")]
    public async Task Preflight_ShouldAllowEachMethodTheTabUses_WithoutCredentials(string method)
    {
        using var factory = Factory(Dashboard);
        using var client = factory.CreateClient();
        using var request = Preflight(Dashboard, method, "x-api-key,content-type");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(Dashboard);
        string.Join(",", response.Headers.GetValues("Access-Control-Allow-Methods")).Should().Contain(method);
        string.Join(",", response.Headers.GetValues("Access-Control-Allow-Headers")).Should().ContainEquivalentOf("content-type");
        response.Headers.Contains("Access-Control-Allow-Credentials").Should().BeFalse();
    }

    [Fact]
    public async Task Preflight_ShouldNotAllowDelete_WhichNoRouteTakes()
    {
        using var factory = Factory(Dashboard);
        using var client = factory.CreateClient();
        using var request = Preflight(Dashboard, "DELETE");

        using var response = await client.SendAsync(request);

        // The browser refuses the call unless DELETE is among the methods the preflight allows.
        var allowed = response.Headers.TryGetValues("Access-Control-Allow-Methods", out var methods) ? string.Join(",", methods) : "";
        allowed.Should().NotContain("DELETE");
    }

    // The tab shows a refused write's field errors, which the browser hands it only when the 400 carries the origin.
    [Fact]
    public async Task Post_ShouldKeepTheOriginOnARefusedWrite_SoTheTabCanReadItsErrors()
    {
        using var factory = Factory(Dashboard);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/positions/cycles")
        {
            Content = new StringContent("{\"underlying\":", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Origin", Dashboard);
        request.Headers.Add(ApiKeyAuthenticationHandler.HeaderName, WriterKey);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(Dashboard);
    }

    [Fact]
    public async Task Preflight_ShouldAllowTheKeyHeader_WhenTheOriginIsTheDashboard()
    {
        using var factory = Factory(Dashboard);
        using var client = factory.CreateClient();
        using var request = Preflight(Dashboard);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(Dashboard);
        string.Join(",", response.Headers.GetValues("Access-Control-Allow-Headers"))
            .Should().ContainEquivalentOf(ApiKeyAuthenticationHandler.HeaderName);
    }

    [Fact]
    public async Task Preflight_ShouldNotAllowTheOrigin_WhenItIsNotConfigured()
    {
        using var factory = Factory(Dashboard);
        using var client = factory.CreateClient();
        using var request = Preflight(Elsewhere);

        using var response = await client.SendAsync(request);

        response.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
    }

    [Fact]
    public async Task Get_ShouldStillReturn401_WhenTheDashboardCallsWithoutAKey()
    {
        using var factory = Factory(Dashboard);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/scanner/filter-schema");
        request.Headers.Add("Origin", Dashboard);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(Dashboard);
    }

    [Fact]
    public async Task Get_ShouldAnswerTheDashboard_WhenItPresentsAKey()
    {
        using var factory = Factory(Dashboard);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/scanner/filter-schema");
        request.Headers.Add("Origin", Dashboard);
        request.Headers.Add(ApiKeyAuthenticationHandler.HeaderName, Key);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(Dashboard);
    }

    [Theory]
    [InlineData("127.0.0.1:5173")]
    [InlineData("http://127.0.0.1:5173/")]
    [InlineData("http://127.0.0.1:5173/positions")]
    [InlineData("*")]
    public void Start_ShouldFail_WhenAnOriginIsNotASchemeHostAndPort(string origin)
    {
        using var factory = Factory(origin);

        var act = () => factory.CreateClient();

        act.Should().Throw<OptionsValidationException>().WithMessage("*Cors:AllowedOrigins*");
    }
}
