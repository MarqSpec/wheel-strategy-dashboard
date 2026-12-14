using System.Net;
using FluentAssertions;
using MarqSpec.WheelStrategyDashboard.Api.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Auth;

// reference: REQUIREMENTS.md §2 (permission groups);
// Host-booting (CONVENTIONS.md §8.1): every write route the host maps, found from its endpoints rather
// than listed, refuses a key issued from the ReadOnly group before anything runs. In-process, Production.
public sealed class ReadOnlyGroupHostTests : IDisposable
{
    private static readonly string ReadOnlyKey = SyntheticKeys.Of("readonly-group", "abcdef");

    private readonly WebApplicationFactory<Program> _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseEnvironment("Production");
        b.UseSetting("ApiKeys:Keys:0:Name", "read-only");
        b.UseSetting("ApiKeys:Keys:0:Key", ReadOnlyKey);
        b.UseSetting("ApiKeys:Keys:0:Group", "ReadOnly");
    });

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task WriteRoutes_ShouldEachReturn403_WhenTheKeyIsIssuedFromTheReadOnlyGroup()
    {
        using var client = _factory.CreateClient();
        var writes = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
                .Where(m => m is not ("GET" or "HEAD" or "OPTIONS"))
                .Select(m => (Method: m, Path: Path(e.RoutePattern))))
            .ToList();

        writes.Should().Contain([("POST", "/api/rules/"), ("POST", "/api/rules/1/versions"), ("POST", "/api/rules/1/archive")]);
        foreach (var (method, path) in writes)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            request.Headers.Add(ApiKeyAuthenticationHandler.HeaderName, ReadOnlyKey);
            using var response = await client.SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{method} {path} is a write");
        }
    }

    // A route's template with every parameter filled with 1, which each route's constraint accepts.
    private static string Path(RoutePattern pattern) =>
        "/" + string.Join('/', pattern.PathSegments.Select(s => string.Concat(s.Parts.Select(p => p switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternParameterPart => "1",
            RoutePatternSeparatorPart separator => separator.Content,
            _ => string.Empty,
        })))) + (pattern.RawText?.EndsWith('/') == true ? "/" : string.Empty);
}
