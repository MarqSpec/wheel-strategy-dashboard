using System.Net;
using MarqSpec.WheelStrategyDashboard.Api.Auth;
using Microsoft.AspNetCore.Authorization;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Auth;

// Host-booting (CONVENTIONS.md §8.1): the fallback policy, the pipeline order and startup validation
// exist only in the composition. In-process TestServer: no network, no database, nothing written. In
// Development the host migrates at start-up (D-9), so the factory swaps EF Core's migrator for one that does
// nothing; only the test that proves validation runs first keeps the real one.
public class ApiKeyAuthHostTests
{
    private const string ReaderKey = "synthetic-reader-key-0123456789abcdef012";
    private const string WriterKey = "synthetic-writer-key-0123456789abcdef012";
    private const string UnknownKey = "synthetic-unknown-key-0123456789abcdef01";

    // The filter schema is a scanner:read route that needs no database.
    private const string ScannerReadRoute = "/api/scanner/filter-schema";

    private static readonly Dictionary<string, string?> TwoKeys = new()
    {
        ["ApiKeys:Keys:0:Name"] = "reader",
        ["ApiKeys:Keys:0:Key"] = ReaderKey,
        ["ApiKeys:Keys:0:Permissions:0"] = "scanner:read",
        ["ApiKeys:Keys:1:Name"] = "writer",
        ["ApiKeys:Keys:1:Key"] = WriterKey,
        ["ApiKeys:Keys:1:Permissions:0"] = "positions:write",
    };

    private static WebApplicationFactory<Program> Factory(
        IReadOnlyDictionary<string, string?> settings, string environment = "Production", bool realMigrator = false) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            foreach (var (name, value) in settings)
            {
                b.UseSetting(name, value);
            }

            if (!realMigrator)
            {
                b.ConfigureTestServices(services =>
                    services.ConfigureDbContext<WheelDbContext>(o => o.ReplaceService<IMigrator, NoMigrator>()));
            }
        });

    // A connection string nothing listens on: a test that keeps the real migrator fails fast if it ever tries the
    // database, whatever Database__ConnectionString the developer has exported for the integration tier.
    private const string UnreachableDatabase = "Host=127.0.0.1;Port=1;Database=none;Username=none;Timeout=1";

    private static async Task<HttpResponseMessage> GetAsync(string path, string? key, string environment)
    {
        using var factory = Factory(TwoKeys, environment);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (key is not null)
        {
            request.Headers.Add(ApiKeyAuthenticationHandler.HeaderName, key);
        }

        return await client.SendAsync(request);
    }

    // Every request case runs in Production and in Development, the environment compose starts.
    public static TheoryData<string> Environments => new() { "Production", "Development" };

    [Theory]
    [MemberData(nameof(Environments))]
    public async Task Get_ShouldReturn401_WhenNoKeyIsPresented(string environment)
    {
        using var response = await GetAsync(ScannerReadRoute, key: null, environment);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [MemberData(nameof(Environments))]
    public async Task Get_ShouldReturn401_WhenTheKeyIsUnknown(string environment)
    {
        using var response = await GetAsync(ScannerReadRoute, UnknownKey, environment);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // Neither response says which keys exist: a missing key and an unknown one read the same.
    [Theory]
    [MemberData(nameof(Environments))]
    public async Task Get_ShouldAnswerAnUnknownKeyExactlyAsAMissingOne_WhenTheKeyIsUnknown(string environment)
    {
        using var missing = await GetAsync(ScannerReadRoute, key: null, environment);
        using var unknown = await GetAsync(ScannerReadRoute, UnknownKey, environment);

        (await unknown.Content.ReadAsStringAsync()).Should().Be(await missing.Content.ReadAsStringAsync());
        unknown.Headers.WwwAuthenticate.ToString().Should().Be(missing.Headers.WwwAuthenticate.ToString());
    }

    [Theory]
    [MemberData(nameof(Environments))]
    public async Task Get_ShouldReturn403_WhenTheKeyLacksTheRoutesPermission(string environment)
    {
        using var response = await GetAsync(ScannerReadRoute, WriterKey, environment);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [MemberData(nameof(Environments))]
    public async Task Get_ShouldNotNameAnyKey_WhenTheKeyLacksTheRoutesPermission(string environment)
    {
        using var response = await GetAsync(ScannerReadRoute, WriterKey, environment);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(WriterKey).And.NotContain("writer").And.NotContain("reader");
    }

    [Theory]
    [MemberData(nameof(Environments))]
    public async Task Get_ShouldReturn200_WhenTheKeyHoldsTheRoutesPermission(string environment)
    {
        using var response = await GetAsync(ScannerReadRoute, ReaderKey, environment);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // NFR-7: Prometheus scrapes /metrics with no key; it carries bounded labels only.
    [Theory]
    [MemberData(nameof(Environments))]
    public async Task Get_ShouldReturn200WithoutAKey_WhenTheRouteIsMetrics(string environment)
    {
        using var response = await GetAsync("/metrics", key: null, environment);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [MemberData(nameof(Environments))]
    public async Task Get_ShouldReturn401_WhenTheRouteDoesNotExist(string environment)
    {
        using var response = await GetAsync("/api/not-a-route", key: null, environment);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // Deny by default: every endpoint names one of REQUIREMENTS.md §2's permissions, or is on this reviewed list.
    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public void Endpoints_ShouldEachRequireAPermission_WhenTheyAreNotOnTheReviewedList(string environment)
    {
        using var factory = Factory(TwoKeys, environment);
        using var client = factory.CreateClient();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .ToList();

        endpoints.Should().NotBeEmpty();
        var unguarded = endpoints
            .Where(e => !RequiresAPermission(e) && !IsReviewedException(e))
            .Select(e => e.RoutePattern.RawText);
        unguarded.Should().BeEmpty();
    }

    private static bool RequiresAPermission(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null
        && endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
            .Any(a => PermissionNames.TryParse(a.Policy, out _));

    private static bool IsReviewedException(RouteEndpoint endpoint) =>
        endpoint.RoutePattern.RawText switch
        {
            // Anonymous on purpose (D-15): Prometheus holds no key.
            "/metrics" => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null,
            // Development only; needs a key, but no permission (D-15).
            "/openapi/{documentName}.json" => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null,
            _ => false,
        };

    // NFR-1: with no key configured the API refuses to start, in every environment.
    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    [InlineData("Staging")]
    public void Start_ShouldRefuse_WhenNoKeyIsConfigured(string environment)
    {
        using var factory = Factory(new Dictionary<string, string?>(), environment);

        var act = () => factory.CreateClient();

        act.Should().Throw<Exception>().Where(e => FullMessage(e).Contains("no API key is configured"));
    }

    // With the real migrator, pointed at a database nothing serves: the key check must stop the host before it
    // tries to migrate. Were the order reversed, the start would fail on the connection instead.
    [Fact]
    public void Start_ShouldRefuseBeforeMigrating_WhenNoKeyIsConfiguredInDevelopment()
    {
        using var factory = Factory(
            new Dictionary<string, string?> { ["Database:ConnectionString"] = UnreachableDatabase },
            "Development",
            realMigrator: true);

        var act = () => factory.CreateClient();

        act.Should().Throw<Exception>().Where(e => FullMessage(e).Contains("no API key is configured"));
    }

    // The same order holds for every validated setting, the market-data options included: an invalid one stops
    // the host before it tries to migrate.
    [Fact]
    public void Start_ShouldRefuseBeforeMigrating_WhenAMarketDataSettingIsInvalidInDevelopment()
    {
        var settings = new Dictionary<string, string?>(TwoKeys)
        {
            ["Database:ConnectionString"] = UnreachableDatabase,
            ["Alpaca:DataBaseUrl"] = "http://market-data.invalid",
        };
        using var factory = Factory(settings, "Development", realMigrator: true);

        var act = () => factory.CreateClient();

        act.Should().Throw<Exception>()
            .Where(e => FullMessage(e).Contains("Alpaca__DataBaseUrl must be an absolute https URL"));
    }

    [Fact]
    public void Start_ShouldNotEchoTheKey_WhenTheConfiguredKeyIsTooShort()
    {
        const string shortKey = "synthetic-short-key";
        using var factory = Factory(new Dictionary<string, string?>
        {
            ["ApiKeys:Keys:0:Name"] = "owner",
            ["ApiKeys:Keys:0:Key"] = shortKey,
            ["ApiKeys:Keys:0:Group"] = "Owner",
        });

        var act = () => factory.CreateClient();

        act.Should().Throw<Exception>().Where(e =>
            FullMessage(e).Contains("at least") && !FullMessage(e).Contains(shortKey));
    }

    private static string FullMessage(Exception e) =>
        e.InnerException is null ? e.Message : $"{e.Message} {FullMessage(e.InnerException)}";

    /// <summary>A migrator that touches no database: the unit tier hosts the API in Development without one.</summary>
    private sealed class NoMigrator : IMigrator
    {
        public void Migrate(string? targetMigration = null)
        {
        }

        public Task MigrateAsync(string? targetMigration = null, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public string GenerateScript(
            string? fromMigration = null,
            string? toMigration = null,
            MigrationsSqlGenerationOptions options = MigrationsSqlGenerationOptions.Default) =>
            throw new NotSupportedException("The unit tier generates no migration script.");

        public bool HasPendingModelChanges() => false;
    }
}
