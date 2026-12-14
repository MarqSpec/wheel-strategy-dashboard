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
using Microsoft.Extensions.Logging;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Auth;

// Host-booting (CONVENTIONS.md §8.1): the fallback policy, the pipeline order and startup validation
// exist only in the composition. In-process TestServer: no network, no database, nothing written. In
// Development the host migrates at start-up (D-9), so the factory swaps EF Core's migrator for one that does
// nothing; only the test that proves validation runs first keeps the real one.
public class ApiKeyAuthHostTests
{
    private static readonly string ReaderKey = SyntheticKeys.Of("reader-key", "abcdef012");
    private static readonly string WriterKey = SyntheticKeys.Of("writer-key", "abcdef012");
    private static readonly string UnknownKey = SyntheticKeys.Of("unknown-key", "abcdef01");
    private static readonly string MetricsKey = SyntheticKeys.Of("metrics-key", "abcdef01");

    // The filter schema is a scanner:read route that needs no database.
    private const string ScannerReadRoute = "/api/scanner/filter-schema";

    private static readonly Dictionary<string, string?> ConfiguredKeys = new()
    {
        ["ApiKeys:Keys:0:Name"] = "reader",
        ["ApiKeys:Keys:0:Key"] = ReaderKey,
        ["ApiKeys:Keys:0:Permissions:0"] = "scanner:read",
        ["ApiKeys:Keys:1:Name"] = "writer",
        ["ApiKeys:Keys:1:Key"] = WriterKey,
        ["ApiKeys:Keys:1:Permissions:0"] = "positions:write",
        ["ApiKeys:Keys:2:Name"] = "prometheus",
        ["ApiKeys:Keys:2:Key"] = MetricsKey,
        ["ApiKeys:Keys:2:Permissions:0"] = "metrics:read",
    };

    private static WebApplicationFactory<Program> Factory(
        IReadOnlyDictionary<string, string?> settings,
        string environment = "Production",
        List<LogLine>? messages = null,
        bool realMigrator = false) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            foreach (var (name, value) in settings)
            {
                b.UseSetting(name, value);
            }

            if (messages is not null)
            {
                b.ConfigureLogging(logging => logging.AddProvider(new CollectingLoggerProvider(messages)));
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
        using var factory = Factory(ConfiguredKeys, environment);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (key is not null)
        {
            request.Headers.Add(ApiKeyAuthenticationHandler.HeaderName, key);
        }

        return await client.SendAsync(request);
    }

    // Every request case runs in Production, Staging, and Development, the environment compose starts.
    public static TheoryData<string> Environments => new() { "Production", "Staging", "Development" };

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

    // D-24: /metrics needs a key holding metrics:read, like every other route (NFR-1); Prometheus presents one.
    [Theory]
    [MemberData(nameof(Environments))]
    public async Task Get_ShouldReturn401_WhenTheRouteIsMetricsAndNoKeyIsPresented(string environment)
    {
        using var response = await GetAsync("/metrics", key: null, environment);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [MemberData(nameof(Environments))]
    public async Task Get_ShouldReturn403_WhenTheRouteIsMetricsAndTheKeyLacksMetricsRead(string environment)
    {
        using var response = await GetAsync("/metrics", ReaderKey, environment);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [MemberData(nameof(Environments))]
    public async Task Get_ShouldReturn200_WhenTheRouteIsMetricsAndTheKeyHoldsMetricsRead(string environment)
    {
        using var response = await GetAsync("/metrics", MetricsKey, environment);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("# TYPE");
    }

    // A metrics key reads the metrics and nothing else: it holds no other permission.
    [Theory]
    [MemberData(nameof(Environments))]
    public async Task Get_ShouldReturn403_WhenTheMetricsKeyCallsAnotherRoute(string environment)
    {
        using var response = await GetAsync(ScannerReadRoute, MetricsKey, environment);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // D-18 still holds: with no key configured, /metrics answers without one, as every route does.
    [Fact]
    public async Task Get_ShouldReturn200_WhenTheRouteIsMetricsAndNoKeyIsConfigured()
    {
        using var factory = Factory(new Dictionary<string, string?>(), "Development");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/metrics", UriKind.Relative));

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
        using var factory = Factory(ConfiguredKeys, environment);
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
            // Development only; needs a key, but no permission (D-15).
            "/openapi/{documentName}.json" => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null,
            _ => false,
        };

    // D-18: Development, whatever the casing, serves without a key and restricts the host.
    [Theory]
    [InlineData("Development")]
    [InlineData("development")]
    public async Task Get_ShouldReturn200_WhenNoKeyIsConfigured(string environment)
    {
        var messages = new List<LogLine>();
        using var factory = Factory(new Dictionary<string, string?>(), environment, messages);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(ScannerReadRoute);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        messages.Should().Contain(m =>
            m.Level == LogLevel.Warning
            && m.Message.Contains($"environment {environment}", StringComparison.Ordinal)
            && m.Message.Contains("DOTNET_ENVIRONMENT names the environment", StringComparison.Ordinal)
            && !m.Message.Contains("OPEN:", StringComparison.Ordinal));
    }

    // Outside Development a keyless API with AllowedHosts '*' or unset does not start.
    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Start_ShouldRefuse_WhenKeylessOutsideDevelopmentAndAllowedHostsIsWildcard(string environment)
    {
        using var factory = Factory(new Dictionary<string, string?>(), environment);

        var act = () => factory.CreateClient();

        act.Should().Throw<Exception>().Where(e =>
            FullMessage(e).Contains("keyless outside Development", StringComparison.Ordinal)
            && FullMessage(e).Contains("AllowedHosts", StringComparison.Ordinal));
    }

    // A star beside a named host is still a wildcard, so the process does not start.
    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Start_ShouldRefuse_WhenKeylessOutsideDevelopmentAndAllowedHostsListsAStar(string environment)
    {
        using var factory = Factory(new Dictionary<string, string?> { ["AllowedHosts"] = "a;*" }, environment);

        var act = () => factory.CreateClient();

        act.Should().Throw<Exception>().Where(e =>
            FullMessage(e).Contains("keyless outside Development", StringComparison.Ordinal)
            && FullMessage(e).Contains("AllowedHosts", StringComparison.Ordinal));
    }

    // A list of separators names no host, so the filter would answer every Host and the process does not start.
    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Start_ShouldRefuse_WhenKeylessOutsideDevelopmentAndAllowedHostsListsNoHost(string environment)
    {
        using var factory = Factory(new Dictionary<string, string?> { ["AllowedHosts"] = ";" }, environment);

        var act = () => factory.CreateClient();

        act.Should().Throw<Exception>().Where(e =>
            FullMessage(e).Contains("keyless outside Development", StringComparison.Ordinal)
            && FullMessage(e).Contains("AllowedHosts", StringComparison.Ordinal));
    }

    // An explicit host list lets a keyless Production API start, and a rebound Host is still 400. The Critical line
    // names the listen address, not AllowedHosts, as what limits who calls it.
    [Fact]
    public async Task Get_ShouldRejectAReboundHost_WhenKeylessOutsideDevelopmentAndHostsAreExplicit()
    {
        var messages = new List<LogLine>();
        using var factory = Factory(
            new Dictionary<string, string?> { ["AllowedHosts"] = "localhost" },
            "Production",
            messages);
        using var client = factory.CreateClient();

        using var allowed = await client.GetAsync(ScannerReadRoute);
        using var rebound = await SendAsync(client, "rebind.evil.example");

        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
        rebound.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        messages.Should().Contain(m =>
            m.Level == LogLevel.Critical
            && m.Message.Contains("OPEN:", StringComparison.Ordinal)
            && m.Message.Contains("Production", StringComparison.Ordinal)
            && m.Message.Contains(
                "Anyone who can reach this address can call every route; AllowedHosts only stops DNS rebinding.",
                StringComparison.Ordinal));
    }

    // A padded entry names the host it looks like: the start-up check and the host filter read the same trimmed list,
    // so the named host is answered and a rebound Host is still 400.
    [Theory]
    [InlineData("localhost ;127.0.0.1")]
    [InlineData(" localhost")]
    [InlineData("; localhost ;")]
    [InlineData("localhost;127.0.0.1")]
    public async Task Get_ShouldAnswerAPaddedHost_WhenKeylessOutsideDevelopment(string allowedHosts)
    {
        using var factory = Factory(new Dictionary<string, string?> { ["AllowedHosts"] = allowedHosts }, "Production");
        using var client = factory.CreateClient();

        using var allowed = await SendAsync(client, "localhost");
        using var rebound = await SendAsync(client, "rebind.evil.example");

        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
        rebound.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // The trim applies with a key too: the host filter runs before authentication either way.
    [Fact]
    public async Task Get_ShouldAnswerAPaddedHost_WhenAKeyIsConfigured()
    {
        var settings = new Dictionary<string, string?>(ConfiguredKeys) { ["AllowedHosts"] = " localhost ;127.0.0.1" };
        using var factory = Factory(settings, "Production");
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyAuthenticationHandler.HeaderName, ReaderKey);

        using var allowed = await SendAsync(client, "localhost");
        using var rebound = await SendAsync(client, "rebind.evil.example");

        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
        rebound.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Get_ShouldReturn401_WhenNoKeyIsConfiguredAndAnUnknownKeyIsPresented()
    {
        using var factory = Factory(new Dictionary<string, string?>(), "Development");
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, ScannerReadRoute);
        request.Headers.Add(ApiKeyAuthenticationHandler.HeaderName, UnknownKey);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Get_ShouldReturn401_WhenAClientHeaderClaimsTheCallIsLocal()
    {
        using var factory = Factory(ConfiguredKeys, "Production");
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, ScannerReadRoute);
        request.Headers.TryAddWithoutValidation("X-Local", "true");
        request.Headers.TryAddWithoutValidation("X-Forwarded-Host", "127.0.0.1");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "127.0.0.1");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // Development, whatever the casing, accepts the Prometheus scrape hosts and refuses any other.
    [Theory]
    [InlineData("Development")]
    [InlineData("development")]
    public async Task Get_ShouldHonorDevelopmentHosts_WhenTheHostHeaderIsSet(string environment)
    {
        using var factory = Factory(new Dictionary<string, string?>(), environment);
        using var client = factory.CreateClient();

        using var prometheus = await SendAsync(client, "wheelstrategydashboard.api:8080");
        using var docker = await SendAsync(client, "host.docker.internal");
        using var rebound = await SendAsync(client, "rebind.evil.example");

        prometheus.StatusCode.Should().Be(HttpStatusCode.OK);
        docker.StatusCode.Should().Be(HttpStatusCode.OK);
        rebound.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // While no key is configured, a write from another origin is refused. A configured key leaves that guard off.
    [Fact]
    public async Task Post_ShouldRefuseAKeylessCrossOriginWrite_WhenNoKeyIsConfigured()
    {
        using var factory = Factory(
            new Dictionary<string, string?>
            {
                ["AllowedHosts"] = "localhost",
                ["Cors:AllowedOrigins:0"] = "http://127.0.0.1:5173",
            },
            "Production");
        using var client = factory.CreateClient();

        using var missing = await PostAsync(client, correlation: null, origin: null);
        using var foreign = await PostAsync(client, correlation: "synthetic-correlation", origin: "http://evil.example");
        using var allowed = await PostAsync(client, correlation: "synthetic-correlation", origin: "http://127.0.0.1:5173");

        missing.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await missing.Content.ReadAsStringAsync()).Should().Contain("X-Correlation-Id");
        foreign.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await foreign.Content.ReadAsStringAsync()).Should().Contain("this origin may not write");
        allowed.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Post_ShouldNotApplyTheKeylessGuard_WhenAKeyIsConfigured()
    {
        using var factory = Factory(ConfiguredKeys, "Production");
        using var client = factory.CreateClient();

        using var response = await PostAsync(client, correlation: null, origin: "http://evil.example");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string host)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ScannerReadRoute);
        request.Headers.Host = host;
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string? correlation, string? origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/scanner/runs");
        if (correlation is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Correlation-Id", correlation);
        }

        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        return await client.SendAsync(request);
    }

    // The same order holds for every validated setting, the market-data options included: an invalid one stops
    // the host before it tries to migrate.
    [Fact]
    public void Start_ShouldRefuseBeforeMigrating_WhenAMarketDataSettingIsInvalidInDevelopment()
    {
        var settings = new Dictionary<string, string?>(ConfiguredKeys)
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
        var shortKey = SyntheticKeys.Named("short-key");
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

    /// <summary>One formatted log line and the level it was written at.</summary>
    private sealed record LogLine(LogLevel Level, string Message);

    /// <summary>Keeps the formatted log lines the host writes, so a test can read the keyless warning.</summary>
    private sealed class CollectingLoggerProvider(List<LogLine> messages) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CollectingLogger(messages);

        public void Dispose()
        {
        }

        private sealed class CollectingLogger(List<LogLine> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                messages.Add(new LogLine(logLevel, formatter(state, exception)));
            }
        }
    }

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
