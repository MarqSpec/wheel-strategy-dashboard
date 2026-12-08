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

/// <summary>
/// The scheduled scan: whether it is on or paused, the filter it repeats, when it runs next, and whether a scan is
/// running now (FR-4, D-29).
/// </summary>
/// <param name="Enabled">Whether the scheduled scan is configured on (<c>Scanner__ScheduleEnabled</c>); off, nothing pauses or resumes it.</param>
/// <param name="IntervalMinutes">Minutes between scheduled scans in the market's sessions.</param>
/// <param name="Paused">Whether the user has paused it (<c>POST /api/scanner/schedule/pause</c>); kept across restarts.</param>
/// <param name="Filter">The filter it repeats, as pinned (<c>PUT /api/scanner/schedule/filter</c>); null until one is pinned.</param>
/// <param name="FilterPinnedAt">When that filter was pinned, UTC; null with it.</param>
/// <param name="NextRunAt">
/// The next scheduled scan, UTC; null when the schedule is off or paused, no filter is pinned, or the market calendar
/// could not be read.
/// </param>
/// <param name="Running">Whether a scan is running now.</param>
public sealed record ScanScheduleView(bool Enabled, int IntervalMinutes, bool Paused, ScanFilter? Filter,
    DateTimeOffset? FilterPinnedAt, DateTimeOffset? NextRunAt, bool Running);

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

    // No preamble, so the reader does not strip a byte-order mark itself.
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Registers the scan service, its options, the one-at-a-time coordinator, the scheduled job and the JSON contracts.</summary>
    public static IServiceCollection AddScannerApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ScannerOptions>()
            .Bind(configuration.GetSection(ScannerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<ScannerOptions>>().Value.ToScanOptions());
        services.AddScoped<ScanService>();
        services.AddScoped<ScanScheduleStore>();
        services.AddSingleton<ScanCoordinator>();
        services.AddSingleton<ScanCalendar>();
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
                "at. A scan already running is 409. It does not change the filter the scheduled scan repeats, which is " +
                "pinned on its own (`PinScanScheduleFilter`, D-29).")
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
            .WithSummary("The scheduled scan: on or paused, its filter, and when it runs next.")
            .WithDescription(
                "Whether the schedule is configured on, whether it is paused, its interval, the filter it repeats as " +
                "pinned (null until one is), the next slot in the market's sessions from the provider's calendar, so " +
                "never on a holiday or after an early close (null when it is off or paused, no filter is pinned, or the " +
                "calendar cannot be read) and whether a scan is running now.")
            .Produces<ScanScheduleView>()
            .RequirePermission(ApiPermission.ScannerRead);

        scanner.MapPut("/schedule/filter", PinFilterAsync)
            .WithName("PinScanScheduleFilter")
            .WithSummary("Pin the ScanFilter document the scheduled scan repeats.")
            .WithDescription(
                "The body is a ScanFilter document, refused as `StartScan` refuses one. It becomes the filter every " +
                "scheduled scan uses until another is pinned; a scan on demand never changes it (D-29). It is kept " +
                "across restarts and starts no scan. The answer is the schedule as `GetScanSchedule` shows it.")
            .Accepts<ScanFilter>("application/json")
            .Produces<ScanScheduleView>()
            .ProducesValidationProblem()
            .RequirePermission(ApiPermission.ScannerRun);

        scanner.MapPost("/schedule/pause", PauseAsync)
            .WithName("PauseScanSchedule")
            .WithSummary("Pause the scheduled scan.")
            .WithDescription(
                "No scheduled scan starts until it is resumed; a scan already running finishes, and a scan on demand " +
                "runs either way. Kept across restarts; pausing a paused schedule changes nothing. The answer is the " +
                "schedule as `GetScanSchedule` shows it.")
            .Produces<ScanScheduleView>()
            .RequirePermission(ApiPermission.ScannerRun);

        scanner.MapPost("/schedule/resume", ResumeAsync)
            .WithName("ResumeScanSchedule")
            .WithSummary("Resume the scheduled scan.")
            .WithDescription(
                "Scheduled scans start again from the next slot. Kept across restarts; resuming a schedule that is not " +
                "paused changes nothing. The answer is the schedule as `GetScanSchedule` shows it.")
            .Produces<ScanScheduleView>()
            .RequirePermission(ApiPermission.ScannerRun);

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
        var read = await ReadFilterAsync(request, scans, cancellationToken);
        if (read.Filter is not { } filter)
        {
            return Refused(read.Errors);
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
        ScanScheduleStore schedule, ScanCoordinator coordinator, ScanCalendar calendar, IOptions<ScannerOptions> options,
        TimeProvider clock, CancellationToken cancellationToken) =>
        TypedResults.Ok(await ViewAsync(await schedule.ReadAsync(cancellationToken), coordinator, calendar, options.Value,
            clock, cancellationToken));

    private static async Task<Results<Ok<ScanScheduleView>, ValidationProblem>> PinFilterAsync(
        HttpRequest request, ScanService scans, ScanScheduleStore schedule, ScanCoordinator coordinator,
        ScanCalendar calendar, IOptions<ScannerOptions> options, TimeProvider clock, CancellationToken cancellationToken)
    {
        var read = await ReadFilterAsync(request, scans, cancellationToken);
        if (read.Filter is not { } filter)
        {
            return Refused(read.Errors);
        }

        var pinned = await schedule.PinAsync(filter, cancellationToken);
        return TypedResults.Ok(await ViewAsync(pinned, coordinator, calendar, options.Value, clock, cancellationToken));
    }

    private static async Task<Ok<ScanScheduleView>> PauseAsync(
        ScanScheduleStore schedule, ScanCoordinator coordinator, ScanCalendar calendar, IOptions<ScannerOptions> options,
        TimeProvider clock, CancellationToken cancellationToken) =>
        TypedResults.Ok(await ViewAsync(await schedule.SetPausedAsync(true, cancellationToken), coordinator, calendar,
            options.Value, clock, cancellationToken));

    private static async Task<Ok<ScanScheduleView>> ResumeAsync(
        ScanScheduleStore schedule, ScanCoordinator coordinator, ScanCalendar calendar, IOptions<ScannerOptions> options,
        TimeProvider clock, CancellationToken cancellationToken) =>
        TypedResults.Ok(await ViewAsync(await schedule.SetPausedAsync(false, cancellationToken), coordinator, calendar,
            options.Value, clock, cancellationToken));

    private static async Task<ScanScheduleView> ViewAsync(ScanScheduleSettings settings, ScanCoordinator coordinator,
        ScanCalendar calendar, ScannerOptions options, TimeProvider clock, CancellationToken cancellationToken)
    {
        var sessions = options.ScheduleEnabled && !settings.Paused && settings.Filter is not null
            ? await calendar.SessionsAsync(cancellationToken)
            : null;
        return new ScanScheduleView(options.ScheduleEnabled, options.IntervalMinutes, settings.Paused, settings.Filter,
            settings.FilterPinnedAt, ScanJob.NextRun(options, settings, sessions, clock.GetUtcNow()), coordinator.IsRunning);
    }

    private static ContentHttpResult FilterSchema() =>
        TypedResults.Text(ScanFilterDocument.Schema, "application/schema+json", Encoding.UTF8);

    private static ValidationProblem Refused(IReadOnlyDictionary<string, string[]> errors) =>
        TypedResults.ValidationProblem(errors, detail: "Validation: correct the fields named and send it again.", title: "Validation");

    // The body as a ScanFilter the rule set it names accepts, or the refusals keyed by field.
    private static async Task<ScanFilterParse> ReadFilterAsync(HttpRequest request, ScanService scans,
        CancellationToken cancellationToken)
    {
        var body = await ReadBodyAsync(request, cancellationToken);
        var parsed = body is null
            ? new ScanFilterParse(null, new Dictionary<string, string[]> { ["body"] = ["The body is larger than a ScanFilter document can be."] })
            : ScanFilterDocument.Parse(body);
        if (parsed.Filter is not { } filter)
        {
            return parsed;
        }

        var refusals = await scans.ValidateAsync(filter, cancellationToken);
        return refusals.Count > 0 ? new ScanFilterParse(null, refusals) : parsed;
    }

    // The body as text, or null when it is longer than MaxBodyBytes. It is read as UTF-8 and nothing else, with a
    // leading byte-order mark kept as U+FEFF: the document reader ignores one, wherever its text comes from (D-25).
    private static async Task<string?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > MaxBodyBytes)
        {
            return null;
        }

        using var reader = new StreamReader(request.Body, Utf8, detectEncodingFromByteOrderMarks: false);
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
