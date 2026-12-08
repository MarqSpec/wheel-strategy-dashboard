using System.Text;
using System.Text.Json;
using MarqSpec.WheelStrategyDashboard.Api.Auth;
using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MarqSpec.WheelStrategyDashboard.Api.Backtest;

// reference: REQUIREMENTS.md UC-4, FR-14, FR-15 (D-12); CONVENTIONS.md §4.2;
/// <summary>
/// The Backtest routes: start a run, follow it, cancel it, and read the stored runs. A run reads the market and
/// simulates every trade; no route places, changes or cancels an order (D-8).
/// </summary>
public static class BacktestEndpoints
{
    /// <summary>How many runs the list returns when it is not told.</summary>
    public const int DefaultLimit = 20;

    /// <summary>The 409 detail of a cancel once the run has started to store how it ended, complete or failed; the dashboard reads its opening words.</summary>
    public const string FinishingConflict =
        "Conflict: that backtest is already finishing, so it can no longer be cancelled; its outcome is being stored.";

    // A request is a few hundred bytes; anything far larger is not one.
    private const int MaxBodyBytes = 16 * 1024;

    // No preamble, so the reader does not strip a byte-order mark itself.
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Maps <c>/api/backtest</c>.</summary>
    public static IEndpointRouteBuilder MapBacktest(this IEndpointRouteBuilder app)
    {
        var backtest = app.MapGroup("/api/backtest").WithTags("Backtest");

        backtest.MapPost("/runs", StartAsync)
            .WithName("StartBacktest")
            .WithSummary("Start a backtest.")
            .WithDescription(
                "Replays the Wheel under a saved rule set (the default when `ruleSetId` is left out) over 1 to 10 " +
                "tickers from `from` to `to`, at most 1,096 days and no later than today, within `startingCash`. " +
                "Fills sell at mid − `spreadFraction` of the spread and buy at mid + the same (0.25 when left out), " +
                "plus `commissionPerContract` (0 when left out) (D-12). A field it breaks is refused under its " +
                "name, and a body that is not such JSON, or is over 16 KiB, under `body`. The run loads the history it needs, from the cache where it can, then simulates in the " +
                "background: the answer is the stored run, `running`, with its progress, and `Location` names the " +
                "route to follow it at. A backtest already running is 409.")
            .Accepts<BacktestRequest>("application/json")
            .Produces<BacktestRunView>(StatusCodes.Status202Accepted)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(ApiPermission.BacktestRun);

        backtest.MapGet("/runs", ListAsync)
            .WithName("ListBacktests")
            .WithSummary("List the stored backtests, newest first.")
            .WithDescription(
                "Each run's inputs, its status and, once complete, its statistics with their sample sizes, without " +
                "its cycles or equity curve. `limit` is 1 to 100, 20 when left out.")
            .Produces<IReadOnlyList<BacktestRunSummary>>()
            .ProducesValidationProblem()
            .RequirePermission(ApiPermission.BacktestRead);

        backtest.MapGet("/runs/{runId:long}", GetAsync)
            .WithName("GetBacktest")
            .WithSummary("Read one backtest, running or not.")
            .WithDescription(
                "Everything it was run on (the rule set as it stood, the fill model, the data settings and the range " +
                "it had data for) and every assumption it applied, its progress while it runs, and once complete its " +
                "statistics, each cycle with its legs, and the equity curve (FR-14). `thinBelow` is the sample size " +
                "under which a statistic is thin (FR-20). 404 when none has that id.")
            .Produces<BacktestRunView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(ApiPermission.BacktestRead);

        backtest.MapPost("/runs/{runId:long}/cancel", CancelAsync)
            .WithName("CancelBacktest")
            .WithSummary("Cancel the running backtest.")
            .WithDescription(
                "Asks the run to stop; it is stored as cancelled, with no partial result, once it does. The answer " +
                "is the run as it stands. 404 when none has that id, 409 when it is not running, and 409 once it has started " +
                "to store how it ended, its result or a failure: the run then ends as that save stores it, complete or " +
                "failed, and the problem's detail begins `Conflict: that backtest is already finishing`.")
            .Produces<BacktestRunView>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(ApiPermission.BacktestRun);

        return app;
    }

    private static async Task<Results<Accepted<BacktestRunView>, ValidationProblem, ProblemHttpResult>> StartAsync(
        HttpRequest request, BacktestService backtests, BacktestCoordinator coordinator, CancellationToken cancellationToken)
    {
        if (await ReadBodyAsync(request, cancellationToken) is not { } body)
        {
            return Refused(new Dictionary<string, string[]> { ["body"] = ["The body is larger than a backtest request can be."] });
        }

        if (Parse(body) is not { } requested)
        {
            return Refused(new Dictionary<string, string[]> { ["body"] = ["The body is not a backtest request: send a JSON object of its fields."] });
        }

        var refusals = await backtests.ValidateAsync(requested, cancellationToken);
        if (refusals.Count > 0)
        {
            return Refused(refusals);
        }

        var started = await coordinator.TryStartAsync(requested, cancellationToken);
        return started is null
            ? TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict",
                detail: "Conflict: a backtest is already running; start another once it ends.")
            : TypedResults.Accepted($"/api/backtest/runs/{started.Summary.Id}", started);
    }

    private static async Task<Results<Ok<IReadOnlyList<BacktestRunSummary>>, ValidationProblem>> ListAsync(
        BacktestService backtests, int? limit, CancellationToken cancellationToken)
    {
        if (limit is < 1 or > BacktestService.MaxList)
        {
            return Refused(new Dictionary<string, string[]> { ["limit"] = [$"The limit must be from 1 to {BacktestService.MaxList}."] });
        }

        return TypedResults.Ok(await backtests.ListAsync(limit ?? DefaultLimit, cancellationToken));
    }

    private static async Task<Results<Ok<BacktestRunView>, ProblemHttpResult>> GetAsync(
        BacktestService backtests, BacktestCoordinator coordinator, long runId, CancellationToken cancellationToken) =>
        await backtests.GetAsync(runId, coordinator.ProgressOf(runId), cancellationToken) is { } run
            ? TypedResults.Ok(run)
            : NotFound();

    private static async Task<Results<Accepted<BacktestRunView>, ProblemHttpResult>> CancelAsync(
        BacktestService backtests, BacktestCoordinator coordinator, long runId, CancellationToken cancellationToken)
    {
        if (await backtests.GetAsync(runId, coordinator.ProgressOf(runId), cancellationToken) is not { } run)
        {
            return NotFound();
        }

        // The coordinator decides against the mark the run sets before it stores how it ended, complete or failed, so a
        // 202 always ends cancelled and a cancel that store beat is a 409.
        var outcome = run.Summary.Status == RunStatus.Running ? coordinator.TryCancel(runId) : CancelOutcome.NotRunning;
        if (outcome != CancelOutcome.Accepted)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict",
                detail: outcome == CancelOutcome.Saving ? FinishingConflict : "Conflict: that backtest is not running.");
        }

        return TypedResults.Accepted($"/api/backtest/runs/{runId}", run);
    }

    private static ProblemHttpResult NotFound() =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "NotFound", detail: "NotFound: no backtest has that id.");

    // One leading byte-order mark is not part of the request (D-25).
    private static BacktestRequest? Parse(string body)
    {
        try
        {
            return JsonSerializer.Deserialize(body.StartsWith('\uFEFF') ? body[1..] : body,
                BacktestJsonContext.Default.BacktestRequest);
        }
        catch (JsonException)
        {
            return null;
        }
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

    private static ValidationProblem Refused(IReadOnlyDictionary<string, string[]> errors) =>
        TypedResults.ValidationProblem(errors, detail: "Validation: correct the fields named and send it again.", title: "Validation");
}
