using MarqSpec.WheelStrategyDashboard.Api;
using MarqSpec.WheelStrategyDashboard.Api.Auth;
using MarqSpec.WheelStrategyDashboard.Api.Backtest;
using MarqSpec.WheelStrategyDashboard.Api.Cors;
using MarqSpec.WheelStrategyDashboard.Api.History;
using MarqSpec.WheelStrategyDashboard.Api.Positions;
using MarqSpec.WheelStrategyDashboard.Api.Rules;
using MarqSpec.WheelStrategyDashboard.Api.Scanner;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

var builder = WebApplication.CreateBuilder(args);

// The host filter gets each AllowedHosts entry trimmed, so a padded entry (" localhost") names the host the start-up
// check below counts it as, instead of matching no Host at all. Applied with or without a key.
if (DevelopmentHosts.Trimmed(builder.Configuration["AllowedHosts"]) is { } trimmedHosts)
{
    builder.WebHost.UseSetting("AllowedHosts", trimmedHosts);
}

// A keyless API never answers every Host. Development defaults to loopback plus the Prometheus hosts, including
// when the environment name is not exactly "Development" and appsettings.Development.json is skipped on Linux.
// Outside Development, a keyless start with AllowedHosts unset, "*", or a list that names no host (";") is refused
// (D-18, T-12, T-14).
var configuredKeys = new ApiKeyOptions();
builder.Configuration.GetSection(ApiKeyOptions.SectionName).Bind(configuredKeys);
if (!ApiKeyOptions.KeyIsRequired(configuredKeys))
{
    if (builder.Environment.IsDevelopment())
    {
        builder.WebHost.UseSetting("AllowedHosts", DevelopmentHosts.Allowed);
    }
    else if (DevelopmentHosts.IsWildcard(builder.Configuration["AllowedHosts"]))
    {
        throw new InvalidOperationException(
            "The API is keyless outside Development and AllowedHosts is '*', unset or names no host. "
            + "Set AllowedHosts to an explicit list with no '*', or configure an API key. "
            + "A keyless API must not answer every Host.");
    }
}

// Postgres connection from the environment (Database__ConnectionString); the EF Core context consumes it.
builder.Services.AddOptions<DatabaseOptions>()
    .Bind(builder.Configuration.GetSection(DatabaseOptions.SectionName));
builder.Services.AddWheelData(sp => sp.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString);

// How long scan candidates are kept (D-6), and the job that applies it. Out-of-range values stop the host at start-up.
builder.Services.AddOptions<ScanRetentionOptions>()
    .Bind(builder.Configuration.GetSection(ScanRetentionOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddOptions<ScanRetentionJobOptions>()
    .Bind(builder.Configuration.GetSection(ScanRetentionJobOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddScoped<IScanRetentionPurge, ScanRetentionPurge>();
builder.Services.AddHostedService<ScanRetentionJob>();

// Market data: Alpaca when Alpaca__KeyId and Alpaca__SecretKey are set, else the synthetic market (UC-5).
builder.Services.AddMarketData(builder.Configuration);
// API keys with per-key permissions from the environment; every endpoint needs a key unless it says otherwise.
builder.Services.AddApiKeyAuth(builder.Configuration);
builder.Services.AddSingleton<KeylessWriteGuard>();
// The dashboard calls the API from its own origin (D-16); Cors__AllowedOrigins__N names the origins allowed.
builder.Services.AddDashboardCors(builder.Configuration);
// Every timestamp a route writes is ISO 8601 UTC ending in Z; dates stay yyyy-MM-dd, and reading takes any offset.
builder.Services.AddUtcTimestamps();
// Positions (UC-2): Wheel cycles and the legs recorded by hand, with their cutoffs against the latest prices.
builder.Services.AddPositionsApi();
// Rule sets (FR-26): saved in versions behind rules:write, archived never deleted (D-30).
builder.Services.AddRulesApi();
// Scanner (UC-1): scans on demand and every 15 minutes in market hours, each run and candidate stored (D-5, D-6).
builder.Services.AddScannerApi(builder.Configuration);
// History (UC-3): the accuracy measures, from the stored scans and cycles and each expired put's path, read hourly.
builder.Services.AddHistoryApi(builder.Configuration);
// Backtest (UC-4): the historical bars it runs on, loaded once and cached with each option bar's IV and delta, and
// the engine that replays the Wheel over them, one run at a time (D-10, D-12).
// ;
builder.Services.AddBacktestApi(builder.Configuration);

// A request that cannot be bound is a 400 problem naming its field, in every environment (CONVENTIONS.md §4.3).
builder.Services.AddApiErrors();

// Metrics for Prometheus at GET /metrics (OBSERVABILITY.md §2).
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("wheelstrategydashboard.api"))
    .WithMetrics(m => m
        .AddAspNetCoreInstrumentation()
        .AddPrometheusExporter());

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var app = builder.Build();

// Configuration is validated before the host starts, in every environment. app.Run() disposes the host when
// start fails, and the in-process test host reads that failure from the same host, so a refusal raised inside
// Run is sometimes ObjectDisposedException instead of the validation error.
// In Development this is also before the migration (D-9): an invalid key entry, or an invalid market-data
// setting, stops the API here rather than migrating first. No key at all does not: the API then serves
// without one (D-18).
// reference: ARCHITECTURE.md D-9
app.Services.GetRequiredService<IStartupValidator>().Validate();

var keyOptions = app.Services.GetRequiredService<IOptions<ApiKeyOptions>>().Value;
if (!ApiKeyOptions.KeyIsRequired(keyOptions))
{
    // DOTNET_ENVIRONMENT names the environment when both it and ASPNETCORE_ENVIRONMENT are set.
    KeylessWriteGuard.LogKeyless(app.Logger, app.Environment);
}

// D-9: migrations are applied at start-up in Development only.
if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<WheelDbContext>().Database.MigrateAsync();
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Domain exceptions become RFC 9457 problems in one place (CONVENTIONS.md §4.3).
app.UseApiErrors();
app.UseHttpsRedirection();

// CORS before authentication: a browser preflight carries no key (D-16).
app.UseDashboardCors();

app.UseMiddleware<KeylessWriteGuard>();

app.UseAuthentication();
app.UseAuthorization();

app.MapScanner();

app.MapPositions();

app.MapRules();

app.MapHistory();

app.MapBacktest();

// A key holding metrics:read, like every other route (NFR-1, D-24); Prometheus reads its key from a file. With no
// key configured the API is keyless (D-18) and /metrics answers without one, as every route does.
app.MapPrometheusScrapingEndpoint().RequirePermission(ApiPermission.MetricsRead);

app.Run();

/// <summary>The API's entry point; public so the unit tier can host it in-process.</summary>
public partial class Program;
