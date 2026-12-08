using System.Text.Json;
using System.Text.Json.Serialization;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.History;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MarqSpec.WheelStrategyDashboard.Core.Backtest;

// reference: REQUIREMENTS.md UC-4, FR-13, FR-14, FR-17, NFR-5;
/// <summary>
/// Stores and runs backtests: checks a request, stores the run with every input it is run on, loads the history it
/// needs through <see cref="BacktestDataLoader"/>, replays it with <see cref="BacktestEngine"/> and stores what it came
/// to. It reads the market and nothing else (D-8).
/// </summary>
public sealed partial class BacktestService(
    WheelDbContext db,
    BacktestDataLoader loader,
    BacktestDataSettings settings,
    TimeProvider clock,
    ILogger<BacktestService> logger)
{
    /// <summary>The most tickers one run may simulate.</summary>
    public const int MaxTickers = 10;

    /// <summary>The longest range one run may cover, in days: three years.</summary>
    public const int MaxDays = 1096;

    /// <summary>The largest cash budget a run accepts.</summary>
    public const decimal MaxStartingCash = 100_000_000m;

    /// <summary>Why a run the caller cancelled stopped.</summary>
    public const string CancelledReason = "The run was cancelled before it finished.";

    /// <summary>The most runs <see cref="ListAsync"/> returns.</summary>
    public const int MaxList = 100;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    /// <summary>Checks a request; returns the refusals keyed by field, empty when it can run.</summary>
    public async Task<IReadOnlyDictionary<string, string[]>> ValidateAsync(BacktestRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (request.Tickers is not { Count: > 0 } tickers || tickers.Count > MaxTickers)
        {
            errors["tickers"] = [$"Enter 1 to {MaxTickers} tickers."];
        }
        else if (tickers.Any(t => !Ticker.TryParse(t?.Trim().ToUpperInvariant(), out _)))
        {
            errors["tickers"] = ["Enter tickers such as SPY."];
        }

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (request.From is not { } from)
        {
            errors["from"] = ["Enter the first date."];
        }

        if (request.To is not { } to)
        {
            errors["to"] = ["Enter the last date."];
        }
        else if (to > today)
        {
            errors["to"] = ["The last date cannot be after today."];
        }
        else if (request.From is { } first && first > to)
        {
            errors["to"] = ["The last date cannot be before the first."];
        }
        else if (request.From is { } start && to.DayNumber - start.DayNumber >= MaxDays)
        {
            errors["to"] = [$"A run covers at most {MaxDays} days."];
        }

        if (request.StartingCash is not { } cash || cash <= 0m || cash > MaxStartingCash)
        {
            errors["startingCash"] = ["Enter cash above 0 and at most 100,000,000."];
        }

        var fill = request.ToFillModel();
        if (fill.SpreadFraction < 0m || fill.SpreadFraction > FillModel.MaxSpreadFraction)
        {
            errors["spreadFraction"] = ["The spread fraction must be from 0 to 0.5."];
        }

        if (fill.CommissionPerContract < 0m)
        {
            errors["commissionPerContract"] = ["The commission per contract cannot be negative."];
        }

        if (request.RuleSetId is { } id)
        {
            var choice = await db.SavedRuleSets.AsNoTracking().ForNewWorkAsync(id, cancellationToken);
            if (choice.RuleSet is not { } saved)
            {
                errors["ruleSetId"] = [choice.Error ?? SavedRuleSetQueries.Unknown];
            }
            else if (saved.Rules.Entry.MaxDaysToExpiry > BacktestDataLoader.MaxDaysToExpiryLimit)
            {
                errors["ruleSetId"] = [$"The rule set's longest days to expiry is over {BacktestDataLoader.MaxDaysToExpiryLimit}."];
            }
        }

        return errors;
    }

    /// <summary>Stores a new run, <see cref="RunStatus.Running"/>, with every input and assumption; the request must have passed <see cref="ValidateAsync"/>.</summary>
    public async Task<BacktestRun> StartAsync(BacktestRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        // D-30: the run takes the newest version of the set named; ValidateAsync has refused an archived one.
        var ruleSet = request.RuleSetId is { } id
            ? (await db.SavedRuleSets.ForNewWorkAsync(id, cancellationToken, allowArchived: true)).RuleSet
                ?? throw new InvalidOperationException(SavedRuleSetQueries.Unknown)
            : await DefaultRuleSet.FindOrAddAsync(db, clock, cancellationToken);
        var fill = request.ToFillModel();
        var run = new BacktestRun
        {
            StartedAt = clock.GetUtcNow(),
            Status = RunStatus.Running,
            SavedRuleSet = ruleSet,
            Tickers = [.. request.Tickers!.Select(t => Ticker.Parse(t.Trim().ToUpperInvariant()).Value)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            FromDate = request.From!.Value,
            ToDate = request.To!.Value,
            StartingCash = request.StartingCash!.Value,
            RulesJson = JsonSerializer.Serialize(ruleSet.Rules, Json),
            FillModelJson = JsonSerializer.Serialize(fill, Json),
            DataSettingsJson = JsonSerializer.Serialize(settings, Json),
            AssumptionsJson = JsonSerializer.Serialize(
                (string[])[.. settings.Assumptions(ruleSet.Rules.Entry.MaxDaysToExpiry), .. BacktestEngine.Assumptions(fill)], Json),
        };
        db.BacktestRuns.Add(run);
        await db.SaveChangesAsync(cancellationToken);
        LogStarted(logger, run.Id, run.Tickers.Count);
        return run;
    }

    /// <summary>
    /// Runs a stored run to its end and stores the result: <see cref="RunStatus.Complete"/>, or
    /// <see cref="RunStatus.Cancelled"/> when <paramref name="cancellationToken"/> stops it, or
    /// <see cref="RunStatus.Failed"/> when the provider fails, each with its reason. A stopped run keeps no partial result.
    /// <paramref name="saving"/> is called after the run's last look at <paramref name="cancellationToken"/> and before
    /// it stores how it ended, complete or failed; from then on the token no longer stops it. It may throw
    /// <see cref="OperationCanceledException"/> to say a cancel got in first: the run is then stored cancelled.
    /// </summary>
    public async Task<BacktestRun> RunAsync(long runId, IProgress<BacktestProgress>? progress, CancellationToken cancellationToken,
        Action? saving = null)
    {
        var run = await db.BacktestRuns.SingleAsync(r => r.Id == runId, CancellationToken.None);
        var rules = JsonSerializer.Deserialize<RuleSet>(run.RulesJson, Json)!;
        var fill = JsonSerializer.Deserialize<FillModel>(run.FillModelJson, Json)!;
        var data = JsonSerializer.Deserialize<BacktestDataSettings>(run.DataSettingsJson, Json)!;
        try
        {
            var freshness = new List<DataFreshness>();
            var histories = new List<BacktestHistory>();
            for (var i = 0; i < run.Tickers.Count; i++)
            {
                progress?.Report(new BacktestProgress(BacktestStep.Loading, i, run.Tickers.Count));
                var loaded = await loader.LoadAsync([run.Tickers[i]], run.FromDate, run.ToDate, rules.Entry.MaxDaysToExpiry,
                    data, cancellationToken);
                freshness.Add(loaded.Freshness);
                histories.AddRange(loaded.Histories);
            }

            progress?.Report(new BacktestProgress(BacktestStep.Simulating, run.Tickers.Count, run.Tickers.Count));
            var market = Market(histories);
            var result = BacktestEngine.Run(
                new BacktestInputs(run.Tickers, run.FromDate, run.ToDate, run.StartingCash, rules, fill, data.SpreadPercent),
                market);
            cancellationToken.ThrowIfCancellationRequested();
            // Before the save's first await, so a cancel the save beats is refused rather than accepted and ignored.
            saving?.Invoke();
            Store(run, result, freshness.DefaultIfEmpty(DataFreshness.Simulated).Max());
            return await FinishAsync(run, RunStatus.Complete, reason: null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return await StopAsync(runId, RunStatus.Cancelled, CancelledReason);
        }
        catch (MarketDataException ex)
        {
            // A failure is marked before it is stored, as the final save is, so a cancel the store beats is refused and
            // one accepted first still ends cancelled. 
            try
            {
                saving?.Invoke();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return await StopAsync(runId, RunStatus.Cancelled, CancelledReason);
            }

            return await StopAsync(runId, RunStatus.Failed, Describe(ex.Kind) + "; the run stopped before it finished.");
        }
    }

    /// <summary>One stored run with its inputs and results; null when none has that id.</summary>
    public async Task<BacktestRunView?> GetAsync(long runId, BacktestProgress? progress, CancellationToken cancellationToken)
    {
        var run = await db.BacktestRuns.AsNoTracking()
            .Include(r => r.SavedRuleSet)
            .Include(r => r.Cycles)
            .AsSplitQuery()
            .SingleOrDefaultAsync(r => r.Id == runId, cancellationToken);
        if (run is null)
        {
            return null;
        }

        return new BacktestRunView(
            Summary(run),
            JsonSerializer.Deserialize<RuleSet>(run.RulesJson, Json)!,
            JsonSerializer.Deserialize<FillModel>(run.FillModelJson, Json)!,
            JsonSerializer.Deserialize<BacktestDataSettings>(run.DataSettingsJson, Json)!,
            run.DataFromDate,
            run.DataToDate,
            JsonSerializer.Deserialize<string[]>(run.AssumptionsJson, Json)!,
            AccuracyMeasures.ThinBelow,
            run.Status == RunStatus.Running ? progress : null,
            [.. run.Cycles.OrderBy(c => c.OpenedOn).ThenBy(c => c.Underlying, StringComparer.Ordinal).ThenBy(c => c.Id)
                .Select(c => new BacktestCycleView(c.Underlying, c.OpenedOn, c.ClosedOn, c.Collateral, c.PremiumCollected,
                    c.Dividends, c.RealizedPnl, c.RealizedReturn, JsonSerializer.Deserialize<SimulatedLeg[]>(c.LegsJson, Json)!))],
            run.EquityJson is { } equity ? JsonSerializer.Deserialize<EquityPoint[]>(equity, Json)! : []);
    }

    /// <summary>The newest <paramref name="limit"/> runs, newest first, without their cycles or equity curves.</summary>
    public async Task<IReadOnlyList<BacktestRunSummary>> ListAsync(int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var runs = await db.BacktestRuns.AsNoTracking()
            .Include(r => r.SavedRuleSet)
            .OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id)
            .Take(Math.Min(limit, MaxList))
            .ToListAsync(cancellationToken);
        var ids = runs.Select(r => r.Id).ToList();
        var counts = await db.BacktestCycles.AsNoTracking()
            .Where(c => ids.Contains(c.BacktestRunId))
            .GroupBy(c => c.BacktestRunId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        return [.. runs.Select(r => Summary(r, counts.GetValueOrDefault(r.Id)))];
    }

    /// <summary>
    /// Closes every run still <see cref="RunStatus.Running"/> as cancelled: called when the API starts, since a run
    /// lives only in the process that ran it. Returns how many were closed.
    /// </summary>
    public async Task<int> CancelInterruptedAsync(CancellationToken cancellationToken)
    {
        var interrupted = await db.BacktestRuns.Where(r => r.Status == RunStatus.Running).ToListAsync(cancellationToken);
        foreach (var run in interrupted)
        {
            run.Status = RunStatus.Cancelled;
            run.CompletedAt = clock.GetUtcNow();
            run.StopReason = "The API stopped during the run.";
        }

        await db.SaveChangesAsync(cancellationToken);
        return interrupted.Count;
    }

    /// <summary>Stores a run as failed with <paramref name="reason"/>, unless it has already ended.</summary>
    public Task FailAsync(long runId, string reason, CancellationToken cancellationToken) =>
        EndAsync(runId, RunStatus.Failed, reason, cancellationToken);

    /// <summary>Stores a run as cancelled, unless it has already ended: a cancel that was accepted before it stopped on an error.</summary>
    public Task CancelAsync(long runId, CancellationToken cancellationToken) =>
        EndAsync(runId, RunStatus.Cancelled, CancelledReason, cancellationToken);

    private async Task EndAsync(long runId, RunStatus status, string reason, CancellationToken cancellationToken)
    {
        var run = await db.BacktestRuns.SingleAsync(r => r.Id == runId, cancellationToken);
        if (run.Status == RunStatus.Running)
        {
            run.Status = status;
            run.StopReason = reason;
            run.CompletedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    // What the cache holds for the run, decided by its request alone (BacktestDataLoader.ReadAsync), so a rerun of the
    // same request reads the same market whatever was loaded in between.
    // The run simulates on what each load read while it held its ticker, not on a second read of the cache: a load
    // of the same ticker at another rate, in another process, could have rewritten its bars since.
    private static BacktestMarket Market(IEnumerable<BacktestHistory> histories)
    {
        var underlying = new List<BacktestUnderlyingBar>();
        var options = new List<BacktestOptionBar>();
        var dividends = new List<BacktestDividend>();
        foreach (var history in histories)
        {
            underlying.AddRange(history.Sessions);
            options.AddRange(history.OptionBars);
            dividends.AddRange(history.Dividends);
        }

        return new BacktestMarket(underlying, options, dividends);
    }

    private static void Store(BacktestRun run, BacktestResult result, DataFreshness freshness)
    {
        run.Freshness = freshness;
        run.DataFromDate = result.DataFrom;
        run.DataToDate = result.DataTo;
        run.EndingEquity = result.EndingEquity;
        run.TotalReturn = result.TotalReturn;
        run.AnnualizedReturn = result.AnnualizedReturn;
        run.MaxDrawdown = result.MaxDrawdown;
        run.AssignmentCount = result.AssignmentCount;
        run.CalledAwayCount = result.CalledAwayCount;
        run.ClosedCycleCount = result.ClosedCycleCount;
        run.TradingDays = result.TradingDays;
        run.EquityJson = JsonSerializer.Serialize(result.Equity, Json);
        foreach (var cycle in result.Cycles)
        {
            run.Cycles.Add(new BacktestCycle
            {
                Underlying = cycle.Underlying,
                OpenedOn = cycle.OpenedOn,
                ClosedOn = cycle.ClosedOn,
                Collateral = cycle.Collateral,
                PremiumCollected = cycle.NetPremium,
                Dividends = cycle.Dividends,
                RealizedPnl = cycle.RealizedPnl,
                RealizedReturn = cycle.RealizedReturn,
                LegsJson = JsonSerializer.Serialize(cycle.Legs, Json),
            });
        }
    }

    private static BacktestRunSummary Summary(BacktestRun run, int? cycleCount = null) => new(
        run.Id,
        run.StartedAt,
        run.CompletedAt,
        run.Status,
        run.StopReason,
        run.SavedRuleSetId,
        run.SavedRuleSet?.Name ?? string.Empty,
        run.Tickers,
        run.FromDate,
        run.ToDate,
        run.StartingCash,
        run.Freshness,
        run is
        {
            Status: RunStatus.Complete, EndingEquity: { } ending, TotalReturn: { } total, MaxDrawdown: { } drawdown,
            AssignmentCount: { } assigned, CalledAwayCount: { } calledAway, ClosedCycleCount: { } closed, TradingDays: { } days
        }
            ? new BacktestStatistics(ending, total, run.AnnualizedReturn, drawdown, assigned, calledAway,
                cycleCount ?? run.Cycles.Count, closed, days)
            : null);

    private static string Describe(MarketDataErrorKind kind) => kind switch
    {
        MarketDataErrorKind.RateLimited => "The provider's rate limit stopped the data load",
        MarketDataErrorKind.Authentication => "The provider refused the configured credentials",
        MarketDataErrorKind.NotEntitled => "The provider's subscription does not cover the data",
        MarketDataErrorKind.Unavailable => "The provider could not be reached",
        _ => "The provider failed",
    };

    // A load stopped part way leaves rows it had not saved; they are dropped, so only the run's end is stored.
    private async Task<BacktestRun> StopAsync(long runId, RunStatus status, string reason)
    {
        db.ChangeTracker.Clear();
        var run = await db.BacktestRuns.SingleAsync(r => r.Id == runId, CancellationToken.None);
        return await FinishAsync(run, status, reason);
    }

    private async Task<BacktestRun> FinishAsync(BacktestRun run, RunStatus status, string? reason)
    {
        run.Status = status;
        run.StopReason = reason;
        run.CompletedAt = clock.GetUtcNow();
        // The run's end is stored even when the caller has cancelled, so it is never left running.
        await db.SaveChangesAsync(CancellationToken.None);
        LogFinished(logger, run.Id, status, run.Cycles.Count);
        return run;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Backtest: run {RunId} started on {Tickers} ticker(s).")]
    private static partial void LogStarted(ILogger logger, long runId, int tickers);

    [LoggerMessage(Level = LogLevel.Information, Message = "Backtest: run {RunId} ended {Status} with {Cycles} cycle(s).")]
    private static partial void LogFinished(ILogger logger, long runId, RunStatus status, int cycles);
}
