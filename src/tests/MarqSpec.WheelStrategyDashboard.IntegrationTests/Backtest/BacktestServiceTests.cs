using System.Globalization;
using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.RuleSets;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Backtest;

// reference: REQUIREMENTS.md UC-4, FR-13, FR-14, FR-17;
// The backtest service against a real, migrated Postgres and the synthetic market at a fixed clock: a request is
// checked, stored with every input, loaded, replayed and stored with what it came to; the same request gives the same
// result; a cancelled or failed run keeps no partial result. The synthetic market prices only its own universe, so the
// tests run on a database of their own, away from the loader's tests on the same tickers.
[Trait("Deployment", "None")]
public sealed class BacktestServiceTests(MigratedDatabaseFixture database) : IClassFixture<MigratedDatabaseFixture>
{
    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 7, 1, 15, 30, 0, TimeSpan.Zero));
    private static readonly DateOnly From = new(2026, 1, 5);
    private static readonly DateOnly To = new(2026, 4, 30);
    private static readonly string[] Sorted = ["ACME", "GLBX"];
    private static readonly BacktestDataSettings Settings = new(StrikeBandPercent: 10m);

    private static RecordingMarket Market() => new(new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions()), Clock));

    private static BacktestRequest Request(params string[] tickers) => new(tickers, From, To, 1_000_000m);

    private static DateOnly Day(string date) => DateOnly.Parse(date, CultureInfo.InvariantCulture);

    private static BacktestService Service(WheelDbContext db, IMarketDataProvider? market = null) =>
        new(db, new BacktestDataLoader(db, market ?? Market(), Clock, NullLogger<BacktestDataLoader>.Instance), Settings, Clock,
            NullLogger<BacktestService>.Instance);

    private async Task<BacktestRun> StartAsync(BacktestRequest request)
    {
        await using var db = database.NewContext();
        return await Service(db).StartAsync(request, CancellationToken.None);
    }

    private async Task<BacktestRun> RunAsync(long runId, IMarketDataProvider? market = null, IProgress<BacktestProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = database.NewContext();
        return await Service(db, market).RunAsync(runId, progress, cancellationToken);
    }

    private async Task<BacktestRunView> ViewAsync(long runId)
    {
        await using var db = database.NewContext();
        return (await Service(db).GetAsync(runId, progress: null, CancellationToken.None))!;
    }

    private async Task<BacktestMarket> MarketAsync(string[] tickers, DateOnly to, int maxDaysToExpiry)
    {
        await using var db = database.NewContext();
        var loader = new BacktestDataLoader(db, Market(), Clock, NullLogger<BacktestDataLoader>.Instance);
        var (underlying, options, dividends) = (new List<BacktestUnderlyingBar>(), new List<BacktestOptionBar>(), new List<BacktestDividend>());
        foreach (var ticker in tickers)
        {
            var history = await loader.ReadAsync(ticker, From, to, maxDaysToExpiry, Settings, CancellationToken.None);
            underlying.AddRange(history.Sessions);
            options.AddRange(history.OptionBars);
            dividends.AddRange(history.Dividends);
        }

        return new BacktestMarket(underlying, options, dividends);
    }

    private async Task ClearAsync(params string[] tickers)
    {
        await using var db = database.NewContext();
        await db.BacktestOptionBars.Where(b => tickers.Contains(b.Underlying)).ExecuteDeleteAsync();
        await db.BacktestUnderlyingBars.Where(b => tickers.Contains(b.Underlying)).ExecuteDeleteAsync();
        await db.BacktestDividends.Where(d => tickers.Contains(d.Underlying)).ExecuteDeleteAsync();
        await db.BacktestDataLoads.Where(l => tickers.Contains(l.Underlying)).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task RunAsync_ShouldStoreTheCyclesEquityAndStatistics_WhenTheRunCompletes()
    {
        var started = await StartAsync(Request("glbx", "ACME", "ACME"));
        var steps = new List<BacktestProgress>();

        var ended = await RunAsync(started.Id, progress: new SynchronousProgress(steps.Add));

        ended.Status.Should().Be(RunStatus.Complete);
        steps.Should().Equal(
            new BacktestProgress(BacktestStep.Loading, 0, 2),
            new BacktestProgress(BacktestStep.Loading, 1, 2),
            new BacktestProgress(BacktestStep.Simulating, 2, 2));
        var view = await ViewAsync(started.Id);
        view.Summary.Should().Match<BacktestRunSummary>(s => s.Status == RunStatus.Complete && s.CompletedAt == Clock.GetUtcNow()
            && s.StopReason == null && s.Freshness == DataFreshness.Simulated && s.RuleSetName == DefaultRuleSet.Name
            && s.Tickers.SequenceEqual(Sorted) && s.From == From && s.To == To && s.StartingCash == 1_000_000m);
        view.Rules.Should().Be(RuleSet.Default);
        view.Fill.Should().Be(FillModel.Default);
        view.Data.Should().Be(Settings);
        view.Progress.Should().BeNull("a run that has ended has no progress");
        view.Assumptions.Should().Contain(BacktestEngine.Assumptions(FillModel.Default))
            .And.Contain(Settings.Assumptions(RuleSet.Default.Entry.MaxDaysToExpiry));

        view.Cycles.Should().NotBeEmpty().And.OnlyContain(c => c.Legs.Count > 0 && (c.Underlying == "ACME" || c.Underlying == "GLBX"));
        view.Cycles.Should().BeInAscendingOrder(c => c.OpenedOn);
        view.Equity.Should().NotBeEmpty().And.BeInAscendingOrder(p => p.Date);
        view.Equity.Should().OnlyContain(p => p.Date >= From && p.Date <= To);
        view.DataFrom.Should().Be(view.Equity[0].Date);
        view.DataTo.Should().Be(view.Equity[^1].Date);

        var statistics = view.Summary.Statistics!;
        statistics.EndingEquity.Should().Be(view.Equity[^1].Equity);
        statistics.TotalReturn.Should().Be(Math.Round((statistics.EndingEquity - 1_000_000m) / 1_000_000m, BacktestEngine.RatioDecimals));
        statistics.TradingDays.Should().Be(view.Equity.Count);
        statistics.CycleCount.Should().Be(view.Cycles.Count);
        statistics.ClosedCycleCount.Should().Be(view.Cycles.Count(c => c.ClosedOn != null));
        statistics.MaxDrawdown.Should().BeInRange(0m, 1m);

        await using var db = database.NewContext();
        var listed = (await Service(db).ListAsync(BacktestService.MaxList, CancellationToken.None)).Single(r => r.Id == started.Id);
        listed.Should().BeEquivalentTo(view.Summary);
    }

    [Fact]
    public async Task RunAsync_ShouldGiveTheSameResult_WhenTheSameRequestRunsAgainFromTheCache()
    {
        var first = await StartAsync(Request("INIT"));
        await RunAsync(first.Id);
        var market = Market();
        var second = await StartAsync(Request("INIT"));

        await RunAsync(second.Id, market);

        market.Calls.Should().BeEmpty("the second run reads the history the first one cached");
        var (one, two) = (await ViewAsync(first.Id), await ViewAsync(second.Id));
        two.Cycles.Should().BeEquivalentTo(one.Cycles, o => o.WithStrictOrdering());
        two.Equity.Should().Equal(one.Equity);
        two.Summary.Statistics.Should().Be(one.Summary.Statistics);
    }

    // A run loads its tickers one by one and then simulates. If a load at another rate, in another process, rewrites
    // a ticker the run has already loaded, the run still simulates on what it loaded, and its result is that of the
    // same run with nothing else running.
    [Fact]
    public async Task RunAsync_ShouldSimulateOnWhatItLoaded_WhenALoadAtAnotherRateRewritesATickerItHasLoaded()
    {
        await ClearAsync("ACME", "GLBX");
        var started = await StartAsync(Request("ACME", "GLBX"));
        var market = Market();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        market.BeforeDailyBars = cancellationToken =>
        {
            if (!market.Calls.Any(c => c.StartsWith("bars GLBX ", StringComparison.Ordinal)))
            {
                return Task.CompletedTask;
            }

            reached.TrySetResult();
            return release.Task.WaitAsync(cancellationToken);
        };

        var run = RunAsync(started.Id, market);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await using (var db = database.NewContext())
        {
            await new BacktestDataLoader(db, Market(), Clock, NullLogger<BacktestDataLoader>.Instance).LoadAsync(
                ["ACME"], From, To, RuleSet.Default.Entry.MaxDaysToExpiry, Settings with { RiskFreeRate = 0.09m },
                CancellationToken.None);
        }

        release.TrySetResult();
        (await run).Status.Should().Be(RunStatus.Complete);

        await ClearAsync("ACME", "GLBX");
        var straight = await StartAsync(Request("ACME", "GLBX"));
        await RunAsync(straight.Id);
        var (raced, alone) = (await ViewAsync(started.Id), await ViewAsync(straight.Id));
        raced.Cycles.Should().Contain(c => c.Underlying == "ACME");
        raced.Cycles.Should().BeEquivalentTo(alone.Cycles, o => o.WithStrictOrdering());
        raced.Equity.Should().Equal(alone.Equity);
        raced.Summary.Statistics.Should().Be(alone.Summary.Statistics);
    }

    [Fact]
    public async Task RunAsync_ShouldReplayAndStoreTheRunsOwnRulesAndFill()
    {
        var rules = RuleSet.Default with
        {
            Entry = RuleSet.Default.Entry with { MinDelta = 0.15m, MaxDelta = 0.35m },
            // No rolls and a wide stop, so puts reach expiry and some are assigned over an ex-date.
            Cutoffs = RuleSet.Default.Cutoffs with
            {
                ProfitTakePercent = 70m,
                RollAtDaysToExpiry = 0,
                RollWhenStrikeTested = false,
                StopLossMultiple = 4m,
            },
        };
        var fill = new FillModel(SpreadFraction: 0.4m, CommissionPerContract: 1.25m);
        long ruleSetId;
        await using (var db = database.NewContext())
        {
            var saved = new SavedRuleSet { Name = $"Own {Guid.NewGuid():N}", Rules = rules, CreatedAt = Clock.GetUtcNow() };
            db.SavedRuleSets.Add(saved);
            await db.SaveChangesAsync();
            ruleSetId = saved.Id;
        }

        string[] tickers = ["ACME", "GLBX", "INIT", "UMBR", "WAYN", "WHLX"];
        var to = new DateOnly(2026, 6, 30);
        var started = await StartAsync(Request(tickers) with
        {
            To = to,
            RuleSetId = ruleSetId,
            SpreadFraction = fill.SpreadFraction,
            CommissionPerContract = fill.CommissionPerContract,
        });

        await RunAsync(started.Id);

        // The engine replayed on the history the run read: under its own rules and fill, and under the defaults.
        var market = await MarketAsync(tickers, to, rules.Entry.MaxDaysToExpiry);
        BacktestResult Replay(RuleSet r, FillModel f) =>
            BacktestEngine.Run(new BacktestInputs(tickers, From, to, 1_000_000m, r, f, Settings.SpreadPercent), market);
        var own = Replay(rules, fill);
        Replay(RuleSet.Default, fill).Equity.Should().NotEqual(own.Equity, "the run's rules change what it trades");
        Replay(rules, FillModel.Default).Equity.Should().NotEqual(own.Equity, "the run's fill changes what it is paid");
        own.MaxDrawdown.Should().BePositive();
        own.Cycles.Should().Contain(c => c.Dividends > 0m, "a dividend counted as premium would show");

        var view = await ViewAsync(started.Id);
        view.Equity.Should().Equal(own.Equity);
        view.Summary.Statistics.Should().Be(new BacktestStatistics(own.EndingEquity, own.TotalReturn, own.AnnualizedReturn,
            own.MaxDrawdown, own.AssignmentCount, own.CalledAwayCount, own.Cycles.Count, own.ClosedCycleCount, own.TradingDays));
        view.Cycles.Select(c => (c.Underlying, c.OpenedOn, c.ClosedOn, c.Collateral, c.NetPremium, c.Dividends,
            c.RealizedPnl, c.RealizedReturn)).Should().Equal(own.Cycles.Select(c => (c.Underlying, c.OpenedOn, c.ClosedOn,
            c.Collateral, c.NetPremium, c.Dividends, c.RealizedPnl, c.RealizedReturn)));
    }

    [Fact]
    public async Task RunAsync_ShouldStoreTheRunAsCancelledWithNoPartialResult_WhenItIsCancelledPartWayThroughTheLoad()
    {
        var started = await StartAsync(Request("STRK"));
        using var cancel = new CancellationTokenSource();
        var market = Market();
        market.BeforeOptionBars = asked =>
        {
            if (asked == 5)
            {
                cancel.Cancel();
            }
        };

        var ended = await RunAsync(started.Id, market, cancellationToken: cancel.Token);

        ended.Status.Should().Be(RunStatus.Cancelled);
        var view = await ViewAsync(started.Id);
        view.Summary.Should().Match<BacktestRunSummary>(s => s.Status == RunStatus.Cancelled && s.StopReason != null
            && s.CompletedAt != null && s.Statistics == null);
        view.Cycles.Should().BeEmpty();
        view.Equity.Should().BeEmpty();
        await using var db = database.NewContext();
        (await db.BacktestUnderlyingBars.AnyAsync(b => b.Underlying == "STRK")).Should().BeFalse("the load it stopped is not kept");
        (await db.BacktestOptionBars.AnyAsync(b => b.Underlying == "STRK")).Should().BeFalse();
        (await db.BacktestDataLoads.AnyAsync(b => b.Underlying == "STRK")).Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_ShouldCallSavingOnceTheSimulationIsDone_AndStopTheRunThere_WhenItCancels()
    {
        var started = await StartAsync(Request("ACME"));
        using var cancel = new CancellationTokenSource();
        var steps = new List<BacktestProgress>();
        (RunStatus Status, int Cycles, BacktestStep? Step)? seen = null;

        await using var db = database.NewContext();
        var ended = await Service(db).RunAsync(started.Id, new SynchronousProgress(steps.Add), cancel.Token, saving: () =>
        {
            using var other = database.NewContext();
            seen = (other.BacktestRuns.AsNoTracking().Single(r => r.Id == started.Id).Status,
                other.BacktestCycles.Count(c => c.BacktestRunId == started.Id), steps.LastOrDefault()?.Step);
            cancel.Cancel();
            cancel.Token.ThrowIfCancellationRequested();
        });

        seen.Should().Be(((RunStatus, int, BacktestStep?))(RunStatus.Running, 0, BacktestStep.Simulating),
            "the hook runs once the simulation is done and before the save stores anything");
        ended.Status.Should().Be(RunStatus.Cancelled, "a cancel the hook lets through still stops the run before its save");
        var view = await ViewAsync(started.Id);
        view.Summary.Statistics.Should().BeNull();
        view.Cycles.Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_ShouldStoreTheRunAsFailedWithTheReason_WhenTheProviderFails()
    {
        var started = await StartAsync(Request("TYRL"));
        var market = Market();
        market.FailOptionBarsAfter = 2;

        var ended = await RunAsync(started.Id, market);

        ended.Status.Should().Be(RunStatus.Failed);
        var view = await ViewAsync(started.Id);
        view.Summary.StopReason.Should().Be("The provider could not be reached; the run stopped before it finished.");
        view.Summary.Statistics.Should().BeNull();
        view.Cycles.Should().BeEmpty();
    }

    [Fact]
    public async Task StartAsync_ShouldKeepTheRulesItRanWith_WhenTheRuleSetIsEditedAfterwards()
    {
        var rules = RuleSet.Default with { Cutoffs = RuleSet.Default.Cutoffs with { ProfitTakePercent = 70m } };
        long ruleSetId;
        await using (var db = database.NewContext())
        {
            var saved = new SavedRuleSet { Name = $"Backtest {Guid.NewGuid():N}", Rules = rules, CreatedAt = Clock.GetUtcNow() };
            db.SavedRuleSets.Add(saved);
            await db.SaveChangesAsync();
            ruleSetId = saved.Id;
        }

        var started = await StartAsync(Request("UMBR") with { RuleSetId = ruleSetId, SpreadFraction = 0.4m, CommissionPerContract = 0m });

        await using (var db = database.NewContext())
        {
            var saved = await db.SavedRuleSets.SingleAsync(r => r.Id == ruleSetId);
            await new RuleSetService(db, Clock).EditAsync(ruleSetId, new RuleSetInput(saved.Name, RuleSet.Default), CancellationToken.None);
        }

        var view = await ViewAsync(started.Id);
        view.Summary.Status.Should().Be(RunStatus.Running);
        view.Summary.RuleSetId.Should().Be(ruleSetId);
        view.Rules.Should().Be(rules, "the run keeps the version it started with, never the edit (D-30)");
        view.Fill.Should().Be(new FillModel(0.4m, 0m));
        view.Assumptions.Should().Contain(BacktestEngine.Assumptions(new FillModel(0.4m, 0m)));
    }

    [Theory]
    [InlineData("tickers", null, "2026-01-05", "2026-04-30", 1000, null, null)]
    [InlineData("tickers", "A,B,C,D,E,F,G,H,I,J,K", "2026-01-05", "2026-04-30", 1000, null, null)]
    [InlineData("tickers", "SPY,not a ticker", "2026-01-05", "2026-04-30", 1000, null, null)]
    [InlineData("from", "SPY", null, "2026-04-30", 1000, null, null)]
    [InlineData("to", "SPY", "2026-01-05", null, 1000, null, null)]
    [InlineData("to", "SPY", "2026-01-05", "2026-07-02", 1000, null, null)]
    [InlineData("to", "SPY", "2026-04-30", "2026-01-05", 1000, null, null)]
    [InlineData("to", "SPY", "2023-07-01", "2026-07-01", 1000, null, null)]
    [InlineData("startingCash", "SPY", "2026-01-05", "2026-04-30", 0, null, null)]
    [InlineData("startingCash", "SPY", "2026-01-05", "2026-04-30", 100_000_001, null, null)]
    [InlineData("spreadFraction", "SPY", "2026-01-05", "2026-04-30", 1000, 0.51, null)]
    [InlineData("spreadFraction", "SPY", "2026-01-05", "2026-04-30", 1000, -0.01, null)]
    [InlineData("commissionPerContract", "SPY", "2026-01-05", "2026-04-30", 1000, null, -0.01)]
    public async Task ValidateAsync_ShouldRefuseTheOneFieldByName_WhenItIsOutOfRange(
        string field, string? tickers, string? from, string? to, double cash, double? spreadFraction, double? commission)
    {
        var request = new BacktestRequest(tickers?.Split(','), from is null ? null : Day(from), to is null ? null : Day(to),
            (decimal)cash, SpreadFraction: (decimal?)spreadFraction, CommissionPerContract: (decimal?)commission);
        await using var db = database.NewContext();

        var errors = await Service(db).ValidateAsync(request, CancellationToken.None);

        errors.Keys.Should().Equal(field);
    }

    [Theory]
    [InlineData("2026-01-05", "2026-07-01")]
    [InlineData("2023-07-02", "2026-07-01")]
    public async Task ValidateAsync_ShouldAcceptTheRange_WhenItEndsTodayWithinTheLongestSpan(string from, string to)
    {
        await using var db = database.NewContext();

        var errors = await Service(db).ValidateAsync(
            new BacktestRequest(["SPY", "qqq "], Day(from), Day(to), 100_000_000m, SpreadFraction: 0.5m,
                CommissionPerContract: 0m), CancellationToken.None);

        errors.Should().BeEmpty();
    }

    [Fact]
    public async Task ValidateAsync_ShouldRefuseTheRuleSet_WhenNoneHasTheIdOrItsExpiryIsBeyondTheLoaderReach()
    {
        long longRuleSetId;
        await using (var db = database.NewContext())
        {
            var saved = new SavedRuleSet
            {
                Name = $"Long {Guid.NewGuid():N}",
                Rules = RuleSet.Default with
                {
                    Entry = RuleSet.Default.Entry with { MaxDaysToExpiry = BacktestDataLoader.MaxDaysToExpiryLimit + 1 },
                },
                CreatedAt = Clock.GetUtcNow(),
            };
            db.SavedRuleSets.Add(saved);
            await db.SaveChangesAsync();
            longRuleSetId = saved.Id;
        }

        await using var context = database.NewContext();
        var service = Service(context);

        (await service.ValidateAsync(Request("SPY") with { RuleSetId = 987_654_321 }, CancellationToken.None)).Keys.Should().Equal("ruleSetId");
        (await service.ValidateAsync(Request("SPY") with { RuleSetId = longRuleSetId }, CancellationToken.None)).Keys.Should().Equal("ruleSetId");
    }

    [Fact]
    public async Task CancelInterruptedAsync_ShouldCloseEveryRunLeftRunning_AndLeaveEndedRunsAsTheyAre()
    {
        var interrupted = await StartAsync(Request("WAYN"));
        var failed = await StartAsync(Request("WHLX"));
        await using (var db = database.NewContext())
        {
            await Service(db).FailAsync(failed.Id, "Stopped for the test.", CancellationToken.None);
        }

        await using (var db = database.NewContext())
        {
            (await Service(db).CancelInterruptedAsync(CancellationToken.None)).Should().BeGreaterThanOrEqualTo(1);
        }

        (await ViewAsync(interrupted.Id)).Summary.Should().Match<BacktestRunSummary>(
            s => s.Status == RunStatus.Cancelled && s.StopReason == "The API stopped during the run.");
        (await ViewAsync(failed.Id)).Summary.Should().Match<BacktestRunSummary>(
            s => s.Status == RunStatus.Failed && s.StopReason == "Stopped for the test.");
    }

    [Fact]
    public async Task FailAsync_ShouldLeaveTheRunAsItIs_WhenItHasAlreadyEnded()
    {
        var started = await StartAsync(Request("ACME"));
        await RunAsync(started.Id);
        await using var db = database.NewContext();

        await Service(db).FailAsync(started.Id, "Too late.", CancellationToken.None);

        (await ViewAsync(started.Id)).Summary.Should().Match<BacktestRunSummary>(s => s.Status == RunStatus.Complete && s.StopReason == null);
    }

    [Fact]
    public async Task GetAsync_ShouldReturnNull_WhenNoRunHasTheId()
    {
        await using var db = database.NewContext();

        (await Service(db).GetAsync(987_654_321, progress: null, CancellationToken.None)).Should().BeNull();
    }

    // Reports on the caller's thread, so the steps are seen in the order they are reported.
    private sealed class SynchronousProgress(Action<BacktestProgress> report) : IProgress<BacktestProgress>
    {
        public void Report(BacktestProgress value) => report(value);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
