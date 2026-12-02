using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MarqSpec.WheelStrategyDashboard.Api.Auth;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Scanning;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.Scanner;

/// <summary>When the scheduled scan runs next, and whether a scan is running now.</summary>
/// <param name="Enabled">Whether the scheduled scan is on (<c>Scanner__ScheduleEnabled</c>).</param>
/// <param name="IntervalMinutes">Minutes between scheduled scans in market hours.</param>
/// <param name="NextRunAt">The next scheduled scan, UTC; null when the schedule is off or no scan has run yet.</param>
/// <param name="Running">Whether a scan is running now.</param>
public sealed record ScanScheduleView(bool Enabled, int IntervalMinutes, DateTimeOffset? NextRunAt, bool Running);

/// <summary>The JSON contracts of the scanner routes, generated at build time (CONVENTIONS.md §3).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ScanRunView))]
[JsonSerializable(typeof(ScanScheduleView))]
[JsonSerializable(typeof(HttpValidationProblemDetails))]
[JsonSerializable(typeof(ProblemDetails))]
internal sealed partial class ScannerJsonContext : JsonSerializerContext;

// reference: REQUIREMENTS.md UC-1, FR-1–FR-7 (D-4, D-5, D-7); CONVENTIONS.md §4.2;
/// <summary>
/// The Scanner routes: start a scan with a <see cref="ScanFilter"/> document and read the stored runs. A scan reads
/// the market and nothing else; no route places, changes or cancels an order (D-8).
/// </summary>
public static class ScannerEndpoints
{
    // A filter document is a few hundred bytes; anything far larger is not one.
    private const int MaxBodyBytes = 16 * 1024;

    /// <summary>Registers the scan service, its options, the one-at-a-time coordinator, the scheduled job and the JSON contracts.</summary>
    public static IServiceCollection AddScannerApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ScannerOptions>()
            .Bind(configuration.GetSection(ScannerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<ScannerOptions>>().Value.ToScanOptions());
        services.AddScoped<ScanService>();
        services.AddSingleton<ScanCoordinator>();
        services.AddHostedService<ScanJob>();
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, ScannerJsonContext.Default));
        return services;
    }

    /// <summary>Maps <c>/api/scanner</c>.</summary>
    public static IEndpointRouteBuilder MapScanner(this IEndpointRouteBuilder app)
    {
        var scanner = app.MapGroup("/api/scanner").WithTags("Scanner");

        scanner.MapPost("/runs", StartAsync)
            .WithName("StartScan")
            .WithSummary("Start a scan with a ScanFilter document.")
            .WithDescription(
                "The body is a ScanFilter document (`GET /api/scanner/filter-schema`); a field it breaks is refused " +
                "under its name (`cash`, `entry.minDelta`), and JSON that does not parse under `body`. The scan runs " +
                "in the background: the answer is the stored run, `running`, and `Location` names the route to read it " +
                "at. A scan already running is 409. The scheduled scan repeats the newest run's filter (D-5).")
            .Accepts<ScanFilter>("application/json")
            .Produces<ScanRunView>(StatusCodes.Status202Accepted)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(ApiPermission.ScannerRun);

        scanner.MapGet("/runs/latest", LatestAsync)
            .WithName("GetLatestScan")
            .WithSummary("Read the newest scan that has ended.")
            .WithDescription(
                "The run with its filter, the entry rules it chose under, how many tickers it read of how many, and " +
                "each ticker listed with its best put, every input it was chosen on and its 90 closes and liquidity " +
                "series, highest projected annualized return first. `partial` means it stopped short, and " +
                "`stopReason` says why (FR-4). When it began where the scan before it, with the same filter, stopped " +
                "short, the list also holds what that scan and the ones it resumed from listed, back to the scan that " +
                "began at the top of the alphabet or until they come round to where the newest stopped: each ticker from the newest scan that read it, with its `runId`, and `slices` names " +
                "each scan and the stretch it read. 404 before the first scan ends.")
            .Produces<ScanRunView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(ApiPermission.ScannerRead);

        scanner.MapGet("/runs/{runId:long}", GetAsync)
            .WithName("GetScan")
            .WithSummary("Read one scan, running or not.")
            .WithDescription("The run as `GetLatestScan` shows it, on its own: `slices` holds only this run. 404 when none has that id.")
            .Produces<ScanRunView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(ApiPermission.ScannerRead);

        scanner.MapGet("/schedule", ScheduleAsync)
            .WithName("GetScanSchedule")
            .WithSummary("When the scheduled scan runs next.")
            .WithDescription(
                "Whether the schedule is on, its interval, the next slot in market hours (null when it is off or no " +
                "scan has run, since it repeats the newest run's filter) and whether a scan is running now.")
            .Produces<ScanScheduleView>()
            .RequirePermission(ApiPermission.ScannerRead);

        scanner.MapGet("/filter-schema", FilterSchema)
            .WithName("GetScanFilterSchema")
            .WithSummary("The ScanFilter document's JSON Schema.")
            .WithDescription("The one schema the API validates a filter with and the dashboard builds it from (FR-6, D-7).")
            .Produces<string>(contentType: "application/schema+json")
            .RequirePermission(ApiPermission.ScannerRead);

        return app;
    }

    private static async Task<Results<Accepted<ScanRunView>, ValidationProblem, ProblemHttpResult>> StartAsync(
        HttpRequest request, ScanService scans, ScanCoordinator coordinator, CancellationToken cancellationToken)
    {
        var body = await ReadBodyAsync(request, cancellationToken);
        var parsed = body is null
            ? new ScanFilterParse(null, new Dictionary<string, string[]> { ["body"] = ["The body is larger than a ScanFilter document can be."] })
            : ScanFilterDocument.Parse(body);
        if (parsed.Filter is not { } filter)
        {
            return Refused(parsed.Errors);
        }

        var refusals = await scans.ValidateAsync(filter, cancellationToken);
        if (refusals.Count > 0)
        {
            return Refused(refusals);
        }

        var started = await coordinator.TryStartAsync(filter, ScanTrigger.OnDemand, cancellationToken);
        return started is null
            ? TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict",
                detail: "Conflict: a scan is already running; start another once it ends (GET /api/scanner/schedule).")
            : TypedResults.Accepted($"/api/scanner/runs/{started.Id}", started);
    }

    private static async Task<Results<Ok<ScanRunView>, ProblemHttpResult>> LatestAsync(ScanService scans, CancellationToken cancellationToken) =>
        await scans.LatestAsync(cancellationToken) is { } latest
            ? TypedResults.Ok(latest)
            : TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "NotFound", detail: "NotFound: no scan has ended yet.");

    private static async Task<Results<Ok<ScanRunView>, ProblemHttpResult>> GetAsync(ScanService scans, long runId, CancellationToken cancellationToken) =>
        await scans.GetAsync(runId, cancellationToken) is { } run
            ? TypedResults.Ok(run)
            : TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "NotFound", detail: "NotFound: no scan has that id.");

    private static async Task<Ok<ScanScheduleView>> ScheduleAsync(
        ScanService scans, ScanCoordinator coordinator, IOptions<ScannerOptions> options, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var hasFilter = await scans.LastFilterAsync(cancellationToken) is not null;
        var settings = options.Value;
        return TypedResults.Ok(new ScanScheduleView(
            settings.ScheduleEnabled, settings.IntervalMinutes, ScanJob.NextRun(settings, hasFilter, clock.GetUtcNow()),
            coordinator.IsRunning));
    }

    private static ContentHttpResult FilterSchema() =>
        TypedResults.Text(ScanFilterDocument.Schema, "application/schema+json", Encoding.UTF8);

    private static ValidationProblem Refused(IReadOnlyDictionary<string, string[]> errors) =>
        TypedResults.ValidationProblem(errors, detail: "Validation: correct the fields named and send it again.", title: "Validation");

    // The body as text, or null when it is longer than MaxBodyBytes.
    private static async Task<string?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > MaxBodyBytes)
        {
            return null;
        }

        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var buffer = new char[MaxBodyBytes + 1];
        var read = 0;
        int chunk;
        while (read <= MaxBodyBytes && (chunk = await reader.ReadAsync(buffer.AsMemory(read), cancellationToken)) > 0)
        {
            read += chunk;
        }

        return read > MaxBodyBytes ? null : new string(buffer, 0, read);
    }
}
