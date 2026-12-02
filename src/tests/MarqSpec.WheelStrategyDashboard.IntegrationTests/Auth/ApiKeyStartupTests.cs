using System.Security.Cryptography;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Auth;

// NFR-1: with no usable key the API refuses to start, in every environment, and says why without the key.
[Trait("Deployment", "None")]
[Collection(AppServerGroup.Name)]
public class ApiKeyStartupTests
{
    [Fact]
    public async Task Start_ShouldExitNonZero_WhenNoKeyIsConfigured()
    {
        await using var server = AppServer.Start(new Dictionary<string, string>());

        var exitCode = await server.WaitForExitAsync();

        exitCode.Should().NotBe(0);
        server.Output.Should().Contain("no API key is configured");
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
