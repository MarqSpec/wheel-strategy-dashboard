using System.Net;
using System.Security.Cryptography;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Auth;

// D-18: with no key configured the API starts and serves without one, and says so. A short key still refuses to
// start, and the message never contains the key.
[Trait("Deployment", "None")]
[Collection(AppServerGroup.Name)]
public class ApiKeyStartupTests
{
    [Fact]
    public async Task Start_ShouldRefuse_WhenKeylessOutsideDevelopmentAndAllowedHostsIsWildcard()
    {
        await using var server = AppServer.Start(new Dictionary<string, string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["DOTNET_ENVIRONMENT"] = "Production",
        });

        var exitCode = await server.WaitForExitAsync();

        exitCode.Should().NotBe(0);
        server.Output.Should().Contain("keyless outside Development");
        server.Output.Should().Contain("AllowedHosts");
    }

    [Fact]
    public async Task Start_ShouldServeWithoutAKey_WhenNoKeyIsConfigured()
    {
        await using var server = AppServer.Start(new Dictionary<string, string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Development",
            ["DOTNET_ENVIRONMENT"] = "Development",
        });
        await server.WaitUntilReadyAsync();

        using var client = new HttpClient { BaseAddress = server.BaseAddress };
        using var response = await client.GetAsync(new Uri("/api/scanner/filter-schema", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        server.Output.Should().Contain("not requiring an API key");
        server.Output.Should().Contain("DOTNET_ENVIRONMENT names the environment");
    }

    // The two variables disagree here, so the environment in force shows which one won: Production refuses a
    // keyless start with AllowedHosts unset, and Development serves. DOTNET_ENVIRONMENT wins either way (D-18).
    [Fact]
    public async Task Start_ShouldRefuse_WhenDotnetEnvironmentIsProductionAndAspNetCoreEnvironmentIsDevelopment()
    {
        await using var server = AppServer.Start(new Dictionary<string, string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Development",
            ["DOTNET_ENVIRONMENT"] = "Production",
        });

        var exitCode = await server.WaitForExitAsync();

        exitCode.Should().NotBe(0);
        server.Output.Should().Contain("keyless outside Development");
    }

    [Fact]
    public async Task Start_ShouldServeInDevelopment_WhenDotnetEnvironmentIsDevelopmentAndAspNetCoreEnvironmentIsProduction()
    {
        await using var server = AppServer.Start(new Dictionary<string, string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["DOTNET_ENVIRONMENT"] = "Development",
        });
        await server.WaitUntilReadyAsync();

        using var client = new HttpClient { BaseAddress = server.BaseAddress };
        using var response = await client.GetAsync(new Uri("/api/scanner/filter-schema", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        server.Output.Should().Contain("not requiring an API key in environment Development");
    }

    [Fact]
    public async Task Start_ShouldExitNonZeroWithoutPrintingTheKey_WhenTheKeyIsTooShort()
    {
        var shortKey = $"synthetic-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6))}";
        await using var server = AppServer.Start(new Dictionary<string, string>
        {
            ["ApiKeys__Keys__0__Name"] = "owner",
            ["ApiKeys__Keys__0__Key"] = shortKey,
            ["ApiKeys__Keys__0__Group"] = "Owner",
        });

        var exitCode = await server.WaitForExitAsync();

        exitCode.Should().NotBe(0);
        server.Output.Should().Contain("shorter than the minimum");
        server.Output.Should().NotContain(shortKey);
    }
}
