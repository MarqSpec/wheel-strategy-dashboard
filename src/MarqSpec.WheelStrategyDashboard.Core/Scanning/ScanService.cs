using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;
using MarqSpec.WheelStrategyDashboard.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MarqSpec.WheelStrategyDashboard.Core.Scanning;

// reference: REQUIREMENTS.md FR-1–FR-5 (D-4, D-5, D-6);
/// <summary>
/// Runs one scan: reads every optionable ticker the provider lists (FR-1), keeps the ones whose best put under the
/// entry rules fits the cash (FR-2, FR-3), and stores the run and each candidate as it is found, with the closes and
/// liquidity the sparklines need (FR-5, FR-7). A rate limit is waited out a few times and then stops the run, which
/// is stored as partial with its reason, never dropped (FR-4, NFR-3). It only reads the market (D-8).
/// </summary>
public sealed partial class ScanService(
    WheelDbContext db,
    IMarketDataProvider market,
    TimeProvider clock,
    ILogger<ScanService> logger,
    ScanOptions? options = null,
    BacktestDataLoader? cache = null,
    BacktestDataSettings? cacheSettings = null)
{
    private readonly ScanOptions _options = options ?? ScanOptions.Default;

    /// <summary>
    /// Checks a filter against the rule set it names: the rule set must exist and the overrides must leave it
    /// consistent. Returns the refusals keyed by field, empty when the filter can run.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string[]>> ValidateAsync(ScanFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        EntryRules entry;
        if (filter.RuleSetId is { } id)
        {
            var choice = await db.SavedRuleSets.AsNoTracking().ForNewWorkAsync(id, cancellationToken);
            if (choice.RuleSet is not { } saved)
            {
                errors["ruleSetId"] = [choice.Error ?? SavedRuleSetQueries.Unknown];
                return errors;
            }

            entry = saved.Rules.Entry;
        }
        else
        {
            entry = (await DefaultRuleSet.NewestAsync(db.SavedRuleSets.AsNoTracking(), cancellationToken))?.Rules.Entry
                ?? RuleSet.Default.Entry;
        }

        if (filter.Entry?.Validate(entry) is { Count: > 0 } contradictions)
        {
            errors["entry"] = [.. contradictions];
        }

        return errors;
    }

    /// <summary>Stores a new run, <see cref="RunStatus.Running"/>, for <paramref name="filter"/>; <see cref="RunAsync"/> does the scan.</summary>
    public async Task<ScanRun> StartAsync(ScanFilter filter, ScanTrigger trigger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        // D-30: the run takes the newest version of the set named. The scheduled job repeats a filter it was not
        // asked to check again, so a set archived since keeps its scans running on that version.
        var ruleSet = filter.RuleSetId is { } id
            ? (await db.SavedRuleSets.ForNewWorkAsync(id, cancellationToken, allowArchived: true)).RuleSet
                ?? throw new InvalidOperationException(SavedRuleSetQueries.Unknown)
            : await DefaultRuleSet.FindOrAddAsync(db, clock, cancellationToken);
        var run = new ScanRun
        {
            StartedAt = clock.GetUtcNow(),
            Status = RunStatus.Running,
            Trigger = trigger,
            CashBudget = filter.Cash,
            FilterJson = ScanFilterDocument.Serialize(filter),
            SavedRuleSet = ruleSet,
        };
        db.ScanRuns.Add(run);
        await db.SaveChangesAsync(cancellationToken);
        return run;
    }

    /// <summary>
    /// Scans for a run <see cref="StartAsync"/> stored, and stores how it ended: complete, partial with its reason,
    /// failed when the universe could not be read, or cancelled when <paramref name="cancellationToken"/> is.
    /// </summary>
    public async Task<ScanRun> RunAsync(long runId, CancellationToken cancellationToken)
    {
        // Read even when the scan is already stopped, so the run is stored as cancelled rather than left running.
        var run = await db.ScanRuns.Include(r => r.SavedRuleSet).SingleAsync(r => r.Id == runId, CancellationToken.None);
        var filter = ScanFilterDocument.Parse(run.FilterJson).Filter
            ?? throw new InvalidOperationException("A stored run's filter no longer reads as a ScanFilter document.");
        var rules = filter.Entry?.ApplyTo(run.SavedRuleSet!.Rules.Entry) ?? run.SavedRuleSet!.Rules.Entry;
        var asOf = MarketDate.Of(clock.GetUtcNow());

        IReadOnlyList<OptionableAsset> universe;
        try
        {
            universe = await WithBackoffAsync(market.GetOptionableAssetsAsync, cancellationToken);
        }
        catch (MarketDataException ex)
        {
            return await FinishAsync(run, RunStatus.Failed, $"{Describe(ex.Kind)} before the list of optionable tickers was read.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return await FinishAsync(run, RunStatus.Cancelled, "The scan was stopped before it read any ticker.");
        }

        var skipped = 0;
        try
        {
            // A run the last one with this filter cut short begins where that one stopped, so a rate limit does not
            // leave the end of the alphabet unread run after run (FR-4, D-5).
            var resumeAt = await ResumePointAsync(run, filter, cancellationToken);
            var order = ScanOrder.Of(universe, resumeAt);
            run.UniverseSize = order.Count;
            // The resume point itself, not the first ticker read: when the ticker the last run stopped at has left
            // the list, the run still begins where that run stopped, and MergedAsync can tell (FR-4).
            run.StartTicker = order.Count == 0 ? null : resumeAt;
            run.NextTicker = order.Count == 0 ? null : order[0].Ticker.Value;
            await db.SaveChangesAsync(cancellationToken);
            for (var i = 0; i < order.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var asset = order[i];
                var next = i + 1 < order.Count ? order[i + 1].Ticker.Value : null;
                try
                {
                    var candidate = await WithBackoffAsync(
                        ct => CandidateAsync(run, asset.Ticker, filter, rules, asOf, ct), cancellationToken);
                    if (candidate is not null)
                    {
                        run.Candidates.Add(candidate);
                    }

                    run.TickersRead++;
                    run.NextTicker = next;
                    await db.SaveChangesAsync(cancellationToken);
                }
                catch (MarketDataException ex) when (!StopsTheRun(ex.Kind))
                {
                    // One ticker the vendor would not serve: the rest are still read, and the run ends partial.
                    skipped++;
                    run.NextTicker = next;
                    LogTickerSkipped(logger, ex.Kind);
                }
            }
        }
        catch (MarketDataException ex)
        {
            return await FinishAsync(run, RunStatus.Partial,
                $"{Describe(ex.Kind)} after {run.TickersRead} of {run.UniverseSize} tickers.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return await FinishAsync(run, RunStatus.Cancelled,
                $"The scan was stopped after {run.TickersRead} of {run.UniverseSize} tickers.");
        }

        return skipped == 0
            ? await FinishAsync(run, RunStatus.Complete, null)
            : await FinishAsync(run, RunStatus.Partial,
                $"The provider would not serve {skipped} of {run.UniverseSize} tickers.");
    }

    /// <summary>
    /// Where <paramref name="run"/> begins: the ticker the newest earlier run that read the universe had not reached
    /// when it stopped, when that run used the same filter; null to begin at the top.
    /// </summary>
    private async Task<string?> ResumePointAsync(ScanRun run, ScanFilter filter, CancellationToken cancellationToken)
    {
        var previous = await db.ScanRuns.AsNoTracking()
            .Where(r => r.Id < run.Id && r.Status != RunStatus.Running && r.UniverseSize > 0)
            .OrderByDescending(r => r.Id) // ids rise in the order runs were stored
            .Select(r => new { r.FilterJson, r.NextTicker })
            .FirstOrDefaultAsync(cancellationToken);
        return previous?.NextTicker is { } next && ScanFilterDocument.Parse(previous.FilterJson).Filter == filter
            ? next
            : null;
    }

    /// <summary>
    /// The newest run that is no longer running, merged with the runs it resumed from (<see cref="MergedAsync"/>);
    /// null before the first one ends.
    /// </summary>
    public async Task<ScanRunView?> LatestAsync(CancellationToken cancellationToken)
    {
        var id = await db.ScanRuns.AsNoTracking()
            .Where(r => r.Status != RunStatus.Running)
            .OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id)
            .Select(r => (long?)r.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return id is { } found ? await MergedAsync(found, cancellationToken) : null;
    }

    /// <summary>One run, running or not, on its own; null when none has that id.</summary>
    public async Task<ScanRunView?> GetAsync(long runId, CancellationToken cancellationToken)
    {
        var run = await LoadAsync(runId, cancellationToken);
        return run is null ? null : View(run, [run]);
    }

    /// <summary>
    /// One run with the runs it resumed from: while a run began where the run before it, with the same filter,
    /// stopped short, that run is added, back to the run that began at the top or until the runs added have come
    /// round to where the newest stopped. Each ticker is shown from the newest run that read it, so a ticker an
    /// earlier run listed and a newer one read again without listing is left out (FR-4). Null when none has that id.
    /// </summary>
    public async Task<ScanRunView?> MergedAsync(long runId, CancellationToken cancellationToken)
    {
        var newest = await LoadAsync(runId, cancellationToken);
        if (newest is null)
        {
            return null;
        }

        var runs = new List<ScanRun> { newest };
        var filter = ScanFilterDocument.Parse(newest.FilterJson).Filter;
        var current = newest;
        while (newest.NextTicker is { } stoppedAt && current.StartTicker is { } start && runs.Count < MaxMergedRuns)
        {
            // The run this one resumed from is the newest earlier one that read the universe (ResumePointAsync).
            var previousId = await db.ScanRuns.AsNoTracking()
                .Where(r => r.Id < current.Id && r.Status != RunStatus.Running && r.UniverseSize > 0)
                .OrderByDescending(r => r.Id)
                .Select(r => (long?)r.Id)
                .FirstOrDefaultAsync(cancellationToken);
            var previous = previousId is { } id ? await LoadAsync(id, cancellationToken) : null;
            if (previous is null || previous.NextTicker != start || ScanFilterDocument.Parse(previous.FilterJson).Filter != filter)
            {
                break;
            }

            runs.Add(previous);
            if (ScanSlices.Read(previous.StartTicker, previous.NextTicker, stoppedAt))
            {
                break; // the runs added have come round to where the newest one stopped: the alphabet is covered.
            }

            current = previous;
        }

        return View(newest, runs);
    }

    // A bound on how far back a merge reads, should run after run stop without reading a ticker.
    private const int MaxMergedRuns = 50;

    private Task<ScanRun?> LoadAsync(long runId, CancellationToken cancellationToken) =>
        db.ScanRuns.AsNoTracking().AsSplitQuery()
            .Include(r => r.SavedRuleSet)
            .Include(r => r.Candidates)
            .SingleOrDefaultAsync(r => r.Id == runId, cancellationToken);

    // The view of `run`, its list made from `runs` (newest first, `run` among them): each ticker from the newest run
    // that read it.
    private static ScanRunView View(ScanRun run, IReadOnlyList<ScanRun> runs)
    {
        var filter = ScanFilterDocument.Parse(run.FilterJson).Filter
            ?? throw new InvalidOperationException("A stored run's filter no longer reads as a ScanFilter document.");
        var ruleSet = run.SavedRuleSet!;
        var candidates = runs
            .SelectMany((slice, i) => slice.Candidates.Where(c =>
                !runs.Take(i).Any(newer => ScanSlices.Read(newer.StartTicker, newer.NextTicker, c.Underlying))))
            .DistinctBy(c => c.Underlying, StringComparer.Ordinal);
        var (freshness, quotedAt) = runs.Aggregate(
            ((DataFreshness?)null, (DateTimeOffset?)null),
            (worst, slice) => slice.Freshness is { } f && slice.QuotedAt is { } at ? Worse(worst, f, at) : worst);
        return new ScanRunView(
            run.Id, run.StartedAt, run.CompletedAt, run.Status, run.Trigger, filter, ruleSet.Id, ruleSet.Name,
            filter.Entry?.ApplyTo(ruleSet.Rules.Entry) ?? ruleSet.Rules.Entry,
            run.UniverseSize, run.TickersRead, run.StopReason, run.StartTicker, freshness, quotedAt,
            [.. runs.Select(r => new ScanSliceView(r.Id, r.StartedAt, r.Status, r.StartTicker, r.NextTicker, r.TickersRead))],
            [.. candidates
                .OrderByDescending(c => c.ProjectedAnnualizedReturn).ThenBy(c => c.Underlying, StringComparer.Ordinal)
                .Select(c => new ScanCandidateView(
                    c.Id, c.ScanRunId, c.Underlying, c.UnderlyingPrice, c.Strike, c.Expiry, c.Dte, c.Delta, c.PremiumPerShare,
                    c.Collateral, c.ProjectedAnnualizedReturn, c.OpenInterest, c.SpreadPercent, c.Freshness, c.QuotedAt,
                    ScanSeries.Closes(c.ClosesJson), ScanSeries.Liquidity(c.LiquidityJson)))]);
    }

    /// <summary>
    /// Closes every run still <see cref="RunStatus.Running"/>: called when the API starts, since a run survives only
    /// in the process that ran it. A run that had read a ticker is marked <see cref="RunStatus.Partial"/> and keeps
    /// its candidates; one that had read none is marked <see cref="RunStatus.Failed"/>. Either way its stop reason
    /// says how far it got. Returns how many were closed.
    /// </summary>
    public async Task<int> FailInterruptedAsync(CancellationToken cancellationToken)
    {
        var interrupted = await db.ScanRuns.Where(r => r.Status == RunStatus.Running).ToListAsync(cancellationToken);
        foreach (var run in interrupted)
        {
            run.Status = run.TickersRead > 0 ? RunStatus.Partial : RunStatus.Failed;
            run.CompletedAt = clock.GetUtcNow();
            run.StopReason = $"The API stopped during the scan, after {run.TickersRead} of {run.UniverseSize} tickers.";
        }

        await db.SaveChangesAsync(cancellationToken);
        return interrupted.Count;
    }

    /// <summary>Stores a run as failed with <paramref name="reason"/>, unless it has already ended.</summary>
    public async Task FailAsync(long runId, string reason, CancellationToken cancellationToken)
    {
        var run = await db.ScanRuns.SingleAsync(r => r.Id == runId, cancellationToken);
        if (run.Status == RunStatus.Running)
        {
            run.Status = RunStatus.Failed;
            run.StopReason = reason;
            run.CompletedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    // A failure that would repeat on every ticker stops the run; one that belongs to a ticker skips only it.
    private static bool StopsTheRun(MarketDataErrorKind kind) =>
        kind is MarketDataErrorKind.RateLimited or MarketDataErrorKind.Unavailable or MarketDataErrorKind.Authentication;

    private static string Describe(MarketDataErrorKind kind) => kind switch
    {
        MarketDataErrorKind.RateLimited => "The provider's rate limit stopped the scan",
        MarketDataErrorKind.Authentication => "The provider refused the configured credentials",
        MarketDataErrorKind.NotEntitled => "The provider's subscription does not cover the data",
        MarketDataErrorKind.Unavailable => "The provider could not be reached",
        _ => "The provider failed",
    };

    private async Task<ScanRun> FinishAsync(ScanRun run, RunStatus status, string? reason)
    {
        run.Status = status;
        run.StopReason = reason;
        run.CompletedAt = clock.GetUtcNow();
        // The run's end is stored even when the caller has cancelled, so it is never left running (FR-4).
        await db.SaveChangesAsync(CancellationToken.None);
        LogFinished(logger, status, run.TickersRead, run.UniverseSize, run.Candidates.Count);
        return run;
    }

    private async Task<T> WithBackoffAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await read(cancellationToken);
            }
            catch (MarketDataException ex) when (ex.Kind == MarketDataErrorKind.RateLimited && attempt < _options.RateLimitRetries)
            {
                var wait = ex.RetryAfter ?? _options.RateLimitBackoff * Math.Pow(2, attempt);
                wait = wait > _options.MaxBackoff ? _options.MaxBackoff : wait;
                LogBackingOff(logger, wait.TotalSeconds, attempt + 1);
                await Task.Delay(wait, clock, cancellationToken);
            }
        }
    }

    private async Task<ScanCandidate?> CandidateAsync(ScanRun run, Ticker ticker, ScanFilter filter, EntryRules rules,
        DateOnly asOf, CancellationToken cancellationToken)
    {
        var quote = await market.GetLatestStockQuoteAsync(ticker, cancellationToken);
        Observe(run, quote.Provenance);
        if ((quote.Last ?? WheelMath.Mid(quote.Bid, quote.Ask)) is not { } price || !filter.AllowsSharePrice(price))
        {
            return null;
        }

        var chain = new List<OptionChainEntry>();
        for (var expiry = asOf.AddDays(rules.MinDaysToExpiry); expiry <= asOf.AddDays(rules.MaxDaysToExpiry); expiry = expiry.AddDays(1))
        {
            if (expiry.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                continue;
            }

            chain.AddRange((await market.GetOptionChainAsync(ticker, expiry, cancellationToken))
                .Where(o => o.Right == Providers.OptionRight.Put));
        }

        foreach (var put in chain)
        {
            Observe(run, put.Provenance);
        }

        var puts = chain.Select(o => new PutQuote(o.Symbol.Value, o.Strike, o.Expiry, o.Bid, o.Ask, o.Delta,
            o.OpenInterest, o.Volume, o.Provenance.AsOf)).ToList();
        if (PutSelection.Best(puts, asOf, filter.Cash, rules) is not { } best)
        {
            return null;
        }

        var contract = chain.Single(o => o.Symbol.Value == best.Put.Symbol);
        var closes = await ClosesAsync(ticker, asOf, cancellationToken);
        var liquidity = await LiquidityAsync(contract, best, asOf, cancellationToken);
        return new ScanCandidate
        {
            Underlying = ticker.Value,
            UnderlyingPrice = price,
            Strike = best.Put.Strike,
            Expiry = best.Put.Expiry,
            Dte = best.DaysToExpiry,
            Delta = best.Put.Delta is { } delta ? Stored(delta) : null,
            PremiumPerShare = Stored(best.PremiumPerShare),
            SpreadPercent = Stored(best.SpreadPercent),
            OpenInterest = best.Put.OpenInterest is { } oi ? (int)Math.Min(oi, int.MaxValue) : null,
            Collateral = best.Collateral,
            ProjectedAnnualizedReturn = Stored(best.ProjectedAnnualizedReturn),
            Freshness = Freshness(contract.Provenance.Freshness),
            QuotedAt = contract.Provenance.AsOf,
            ClosesJson = ScanSeries.Write(closes),
            LiquidityJson = ScanSeries.Write(liquidity),
        };
    }

    private async Task<IReadOnlyList<ClosePoint>> ClosesAsync(Ticker ticker, DateOnly asOf, CancellationToken cancellationToken)
    {
        // 90 sessions fit in about 130 calendar days; take two weeks more for holidays. Completed sessions come from
        // the backtest cache; today's bar stays on the provider (D-21).
        var first = asOf.AddDays(-(_options.Closes * 7 / 5) - 14);
        var bars = cache is not null && cacheSettings is not null
            ? await cache.ReadDailyBarsAsync(ticker, first, asOf, cacheSettings.Feed, cancellationToken)
            : await market.GetDailyBarsAsync(ticker, first, asOf, cancellationToken);
        return [.. bars.TakeLast(_options.Closes).Select(b => new ClosePoint(b.Date, b.Close))];
    }

    private async Task<IReadOnlyList<LiquidityPoint>> LiquidityAsync(OptionChainEntry contract, PutChoice best,
        DateOnly asOf, CancellationToken cancellationToken)
    {
        var first = asOf.AddDays(-_options.LiquidityDays);
        var optionBars = cache is not null && cacheSettings is not null
            ? await cache.ReadOptionBarsAsync(contract.Symbol, first, asOf, cacheSettings.Feed, cancellationToken)
            : await market.GetOptionBarsAsync(contract.Symbol, first, asOf, cancellationToken);
        var volumes = optionBars.ToDictionary(b => b.Date, b => (long?)b.Volume);

        // Open interest and spread have no history at the vendor: the scans that showed this put kept them.
        var since = MarketDate.AtNewYork(first, TimeSpan.Zero).ToUniversalTime();
        var shown = await db.ScanCandidates.AsNoTracking()
            .Where(c => c.Underlying == contract.Underlying.Value && c.Strike == contract.Strike && c.Expiry == contract.Expiry
                && c.QuotedAt >= since)
            .Select(c => new { c.QuotedAt, c.OpenInterest, c.SpreadPercent })
            .ToListAsync(cancellationToken);
        var byDay = shown
            .GroupBy(c => MarketDate.Of(c.QuotedAt))
            .ToDictionary(g => g.Key, g => g.MaxBy(c => c.QuotedAt)!);

        var days = volumes.Keys.Union(byDay.Keys).Where(d => d < asOf).Order();
        var points = days.Select(day => new LiquidityPoint(
            day,
            volumes.GetValueOrDefault(day),
            byDay.TryGetValue(day, out var s) ? s.OpenInterest : null,
            byDay.TryGetValue(day, out var t) ? t.SpreadPercent : null)).ToList();
        points.Add(new LiquidityPoint(asOf, contract.Volume ?? volumes.GetValueOrDefault(asOf), contract.OpenInterest, Stored(best.SpreadPercent)));
        return points;
    }

    // Every decimal column keeps six places (WheelDbContext): round here, as Postgres does, so the run returned,
    // the stored candidate and its liquidity series agree to the digit.
    private static decimal Stored(decimal value) => Math.Round(value, 6, MidpointRounding.AwayFromZero);

    // Keeps on the run the least live data read so far, at the oldest time read at that freshness (FR-17).
    private static void Observe(ScanRun run, Provenance provenance) =>
        (run.Freshness, run.QuotedAt) = Worse((run.Freshness, run.QuotedAt), Freshness(provenance.Freshness), provenance.AsOf);

    // The less live of `worst` and data read at `freshness` as of `at`; between two equally live, the older time
    // (FR-17: a badge says how old the oldest data behind the value is).
    private static (DataFreshness? Freshness, DateTimeOffset? QuotedAt) Worse(
        (DataFreshness? Freshness, DateTimeOffset? QuotedAt) worst, DataFreshness freshness, DateTimeOffset at) =>
        worst switch
        {
            ({ } seen, { } seenAt) when seen > freshness || (seen == freshness && seenAt <= at) => worst,
            _ => (freshness, at),
        };

    private static DataFreshness Freshness(Providers.Freshness freshness) => freshness switch
    {
        Providers.Freshness.Live => DataFreshness.Live,
        Providers.Freshness.Delayed => DataFreshness.Delayed,
        _ => DataFreshness.Simulated,
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scan: the provider's rate limit was reached; waiting {Seconds} s before try {Attempt}.")]
    private static partial void LogBackingOff(ILogger logger, double seconds, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scan: a ticker was skipped after a {Kind} provider failure.")]
    private static partial void LogTickerSkipped(ILogger logger, MarketDataErrorKind kind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scan finished {Status}: {Read} of {Universe} tickers read, {Candidates} listed.")]
    private static partial void LogFinished(ILogger logger, RunStatus status, int read, int universe, int candidates);
}
