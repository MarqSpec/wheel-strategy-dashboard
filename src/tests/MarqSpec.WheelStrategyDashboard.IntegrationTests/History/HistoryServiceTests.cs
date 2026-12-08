using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.History;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.History;

// reference: REQUIREMENTS.md FR-12;
// The put-path reader and the History measures against a real, migrated Postgres and the synthetic market at a fixed
// clock: an expired put is read once and followed; one not yet expired waits; a linked closed cycle shows its projected
// and realized return. Every test keeps to its own ticker and dates, so others' rows do not reach it.
[Collection(MigratedDatabaseGroup.Name)]
[Trait("Deployment", "None")]
public sealed class HistoryServiceTests(MigratedDatabaseFixture database)
{
    // Wednesday 2026-07-01, 11:30 in New York: two put expiries of May have settled, one of late June has not.
    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 7, 1, 15, 30, 0, TimeSpan.Zero));
    private static readonly DateTimeOffset Quoted = new(2026, 4, 1, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly MayExpiry = new(2026, 5, 15);
    private static readonly DateOnly JuneExpiry = new(2026, 6, 26);

    private static SyntheticMarketDataProvider Market() => new(Options.Create(new SyntheticMarketOptions()), Clock);

    private static async Task<decimal> StrikeBelowAsync(string ticker)
    {
        var bars = await Market().GetDailyBarsAsync(Ticker.Parse(ticker), new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 1), CancellationToken.None);
        return Math.Round(bars.Single().Close * 0.95m, 0);
    }

    private static ScanCandidate Candidate(string ticker, decimal strike, DateOnly expiry, DateTimeOffset quotedAt) => new()
    {
        Underlying = ticker,
        UnderlyingPrice = strike / 0.95m,
        Strike = strike,
        Expiry = expiry,
        Dte = expiry.DayNumber - DateOnly.FromDateTime(quotedAt.UtcDateTime).DayNumber,
        Delta = -0.22m,
        PremiumPerShare = 1.00m,
        SpreadPercent = 5m,
        OpenInterest = 800,
        Collateral = strike * 100m,
        ProjectedAnnualizedReturn = 0.20m,
        Freshness = DataFreshness.Simulated,
        QuotedAt = quotedAt,
    };

    private async Task<ScanRun> SaveRunAsync(params ScanCandidate[] candidates)
    {
        var run = Seed.ScanRun(Seed.RuleSet(), Quoted.AddMinutes(-2));
        foreach (var candidate in candidates)
        {
            run.Candidates.Add(candidate);
        }

        await using var write = database.NewContext();
        write.Add(run);
        await write.SaveChangesAsync();
        return run;
    }

    private async Task ReadPathsAsync(IMarketDataProvider? market = null, TimeProvider? clock = null)
    {
        await using var db = database.NewContext();
        await new PutPathReader(db, market ?? Market(), clock ?? Clock, NullLogger<PutPathReader>.Instance)
            .ReadDueAsync(1000, CancellationToken.None);
    }

    private async Task<PutPath?> PathAsync(string ticker, decimal strike)
    {
        await using var read = database.NewContext();
        return await read.PutPaths.SingleOrDefaultAsync(p => p.Underlying == ticker && p.Strike == strike && p.Expiry == MayExpiry);
    }

    private async Task<HistoryView> MeasureAsync(string ticker, DateOnly? from = null, DateOnly? to = null)
    {
        await using var db = database.NewContext();
        return await new HistoryService(db, Clock).MeasureAsync(
            new HistoryQuery(ticker, from ?? new DateOnly(2026, 3, 1), to ?? new DateOnly(2026, 4, 30)), 10, CancellationToken.None);
    }

    private async Task SaveClosedCycleAsync(ScanRun run, ScanCandidate linked, DateTimeOffset closed, DateTimeOffset? voidedAt = null)
    {
        var opened = closed.AddDays(-28);
        await using var write = database.NewContext();
        write.Add(new WheelCycle
        {
            Underlying = linked.Underlying,
            OpenedAt = opened,
            ClosedAt = closed,
            SavedRuleSetId = run.SavedRuleSetId,
            ScanCandidateId = linked.Id,
            VoidedAt = voidedAt,
            VoidReason = voidedAt is null ? null : "Entered twice (synthetic)",
            Legs =
            {
                new Leg
                {
                    Kind = LegKind.SellCashSecuredPut, Underlying = linked.Underlying, Strike = linked.Strike, Expiry = linked.Expiry,
                    Right = Core.Wheel.OptionRight.Put, Contracts = 1, PremiumPerShare = 1.00m, Fees = 1.00m, FilledAt = opened,
                },
                new Leg
                {
                    Kind = LegKind.BuyToClose, Underlying = linked.Underlying, Strike = linked.Strike, Expiry = linked.Expiry,
                    Right = Core.Wheel.OptionRight.Put, Contracts = 1, BuyBackPerShare = 0.40m, Fees = 1.00m, FilledAt = closed,
                },
            },
        });
        await write.SaveChangesAsync();
    }

    // A put assigned 10 days before its expiry, its shares then sold: an early assignment. With
    // voidEarly, that assignment is voided as a mistake and the put is assigned on its expiry date instead.
    private async Task SaveEarlyAssignedCycleAsync(ScanRun run, ScanCandidate linked, DateTimeOffset closed, bool voidEarly = false)
    {
        var opened = closed.AddDays(-28);
        var assigned = new DateTimeOffset(linked.Expiry.AddDays(-10), new TimeOnly(15, 0), TimeSpan.Zero);
        Leg Leg(LegKind kind, DateTimeOffset filledAt) => new()
        {
            Kind = kind,
            Underlying = linked.Underlying,
            Strike = linked.Strike,
            Expiry = linked.Expiry,
            Right = Core.Wheel.OptionRight.Put,
            Contracts = 1,
            PremiumPerShare = kind == LegKind.SellCashSecuredPut ? 1.00m : 0m,
            FilledAt = filledAt,
        };
        var early = Leg(LegKind.Assignment, assigned);
        await using var write = database.NewContext();
        var cycle = new WheelCycle
        {
            Underlying = linked.Underlying,
            OpenedAt = opened,
            ClosedAt = closed,
            SavedRuleSetId = run.SavedRuleSetId,
            ScanCandidateId = linked.Id,
            Legs =
            {
                Leg(LegKind.SellCashSecuredPut, opened),
                early,
                new Leg
                {
                    Kind = LegKind.SharesSold, Underlying = linked.Underlying, Strike = linked.Strike, Expiry = DateOnly.FromDateTime(closed.UtcDateTime),
                    Right = Core.Wheel.OptionRight.Call, Contracts = 1, FilledAt = closed,
                },
            },
        };
        if (voidEarly)
        {
            early.VoidedAt = assigned.AddDays(1);
            early.VoidReason = "Entered before the real assignment (synthetic)";
            // Assigned at 3 PM New York time on its expiry date: not early.
            cycle.Legs.Add(Leg(LegKind.Assignment, new DateTimeOffset(linked.Expiry, new TimeOnly(19, 0), TimeSpan.Zero)));
        }

        write.Add(cycle);
        await write.SaveChangesAsync();
    }

    [Fact]
    public async Task Measure_ShouldNotMarkACycle_WhenItsOnlyEarlyAssignmentIsVoid()
    {
        var voided = Candidate("VOID", 40m, new DateOnly(2026, 4, 17), Quoted);
        var run = await SaveRunAsync(voided);
        await SaveEarlyAssignedCycleAsync(run, voided, new DateTimeOffset(2026, 4, 22, 19, 0, 0, TimeSpan.Zero), voidEarly: true);

        var view = await MeasureAsync("VOID");

        view.ProjectedVsRealized.Cycles.Select(c => (c.ScanCandidateId, c.EarlyAssignment))
            .Should().BeEquivalentTo([(voided.Id, false)]);
    }

    [Fact]
    public async Task Measure_ShouldMarkACycle_WhenItsPutWasAssignedBeforeExpiry()
    {
        var early = Candidate("ERLY", 40m, new DateOnly(2026, 4, 17), Quoted);
        var held = Candidate("ERLY", 41m, MayExpiry, Quoted);
        var run = await SaveRunAsync(early, held);
        await SaveEarlyAssignedCycleAsync(run, early, new DateTimeOffset(2026, 4, 22, 19, 0, 0, TimeSpan.Zero));
        await SaveClosedCycleAsync(run, held, new DateTimeOffset(2026, 4, 29, 19, 0, 0, TimeSpan.Zero));

        var view = await MeasureAsync("ERLY");

        view.ProjectedVsRealized.Cycles.Select(c => (c.ScanCandidateId, c.EarlyAssignment))
            .Should().BeEquivalentTo([(early.Id, true), (held.Id, false)]);
    }

    [Fact]
    public async Task ReadDue_ShouldStoreTheExpiredPutsPathOnce_AndLeaveTheOneNotYetSettled()
    {
        var strike = await StrikeBelowAsync("GLBX");
        await SaveRunAsync(
            Candidate("GLBX", strike, MayExpiry, Quoted),
            Candidate("GLBX", strike, MayExpiry, Quoted.AddDays(1)),
            Candidate("GLBX", strike, JuneExpiry, Quoted));

        await ReadPathsAsync();
        await ReadPathsAsync();

        await using var read = database.NewContext();
        var paths = await read.PutPaths.Where(p => p.Underlying == "GLBX" && p.Strike == strike).ToListAsync();
        var path = paths.Should().ContainSingle().Which;
        path.Expiry.Should().Be(MayExpiry);
        path.FirstDate.Should().Be(new DateOnly(2026, 4, 1));
        path.LastDate.Should().Be(MayExpiry.AddDays(PutPathReader.SettleDays));
        path.Freshness.Should().Be(DataFreshness.Simulated);
        var days = HistoryService.Days(path.DaysJson);
        days[0].Date.Should().Be(new DateOnly(2026, 4, 1));
        days[^1].Date.Should().BeOnOrBefore(path.LastDate);
        days.Should().Contain(d => d.OptionClose != null);
        days.Where(d => d.Date > MayExpiry).Should().NotBeEmpty().And.OnlyContain(d => d.OptionClose == null);
    }

    [Fact]
    public async Task Measure_ShouldFollowEachPutOnceAsItsFirstScanShowedIt()
    {
        var strike = await StrikeBelowAsync("INIT");
        await SaveRunAsync(
            Candidate("INIT", strike, MayExpiry, Quoted),
            Candidate("INIT", strike, MayExpiry, Quoted.AddDays(2)),
            Candidate("INIT", strike, JuneExpiry, Quoted));
        await ReadPathsAsync();

        var view = await MeasureAsync("INIT");

        view.Ticker.Should().Be("INIT");
        view.Freshness.Should().Equal(DataFreshness.Simulated);
        view.Picks.Candidates.Should().Be(3);
        view.Picks.Puts.Should().Be(2);
        view.Picks.NotYetFollowed.Should().Be(1);
        view.Picks.SampleSize.Should().Be(1);
        view.Picks.Thin.Should().BeTrue();
        view.Picks.Outcomes.Sum(o => o.Count).Should().Be(1);
        view.Assignment.SampleSize.Should().Be(1);
        view.Assignment.Buckets.Should().ContainSingle().Which.From.Should().Be(0.20m);
        view.Cutoffs.SampleSize.Should().Be(1);
        view.Cutoffs.FollowingDays.Should().Be(10);

        // The stored path gives the same answer as following it directly.
        await using var read = database.NewContext();
        var path = await read.PutPaths.SingleAsync(p => p.Underlying == "INIT" && p.Strike == strike && p.Expiry == MayExpiry);
        var direct = PutFollowUp.Of(
            new FollowedPut("INIT", strike, MayExpiry, new DateOnly(2026, 4, 1), -0.22m, 1.00m, Seed.RuleSet().Rules.Cutoffs,
                HistoryService.Days(path.DaysJson), path.Freshness),
            10);
        view.Picks.Outcomes.Single(o => o.Count == 1).Outcome.Should().Be(direct.Outcome);
    }

    [Fact]
    public async Task Measure_ShouldShowAClosedLinkedCyclesProjectedAndRealizedReturn_AndLeaveOutAVoidOne()
    {
        var candidate = Candidate("UMBR", 40m, MayExpiry, Quoted);
        var voided = Candidate("UMBR", 41m, MayExpiry, Quoted);
        var run = await SaveRunAsync(candidate, voided);
        var closed = new DateTimeOffset(2026, 4, 29, 19, 0, 0, TimeSpan.Zero);
        await SaveClosedCycleAsync(run, candidate, closed);
        await SaveClosedCycleAsync(run, voided, closed, voidedAt: closed);

        var view = await MeasureAsync("UMBR");

        // Profit: 1.00 × 100 − 1.00, less 0.40 × 100 + 1.00 = 58; on 4,000 of collateral over 28 days.
        var row = view.ProjectedVsRealized.Cycles.Should().ContainSingle().Which;
        row.ScanCandidateId.Should().Be(candidate.Id);
        row.ProjectedAnnualizedReturn.Should().Be(0.20m);
        row.ProjectedPremiumPerShare.Should().Be(1.00m, "the projection's inputs are shown with it (FR-19)");
        row.ProjectedCollateral.Should().Be(4000m);
        row.ProjectedDte.Should().Be(candidate.Dte);
        row.Profit.Should().Be(58m);
        row.Capital.Should().Be(4000m);
        row.DaysHeld.Should().Be(28);
        row.RealizedAnnualizedReturn.Should().Be(WheelMath.AnnualizedReturn(58m, 4000m, 28));
        view.ProjectedVsRealized.Thin.Should().BeTrue();
        view.Tickers.Should().Contain("UMBR");
    }

    // UC-3: a cycle counts in the range its close falls in, on the New York date.
    [Fact]
    public async Task Measure_ShouldKeepTheCyclesClosedInTheRange()
    {
        var before = Candidate("CYRG", 40m, MayExpiry, Quoted);
        var inside = Candidate("CYRG", 41m, MayExpiry, Quoted);
        var after = Candidate("CYRG", 42m, MayExpiry, Quoted);
        var run = await SaveRunAsync(before, inside, after);
        // 23:30 New York on 2026-03-31 and 00:30 on 2026-05-01, each just outside April; 2026-04-15 inside it.
        await SaveClosedCycleAsync(run, before, new DateTimeOffset(2026, 4, 1, 3, 30, 0, TimeSpan.Zero));
        await SaveClosedCycleAsync(run, inside, new DateTimeOffset(2026, 4, 15, 19, 0, 0, TimeSpan.Zero));
        await SaveClosedCycleAsync(run, after, new DateTimeOffset(2026, 5, 1, 4, 30, 0, TimeSpan.Zero));

        var view = await MeasureAsync("CYRG", new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 30));

        view.ProjectedVsRealized.Cycles.Should().ContainSingle().Which.ScanCandidateId.Should().Be(inside.Id);
    }

    // FR-12: a put is followed as its first scan of all showed it, and the range keeps the puts first scanned in it, so
    // the same contract is never followed from a later scan because the range starts after its first.
    [Fact]
    public async Task Measure_ShouldKeepThePutsFirstScannedInTheRange_AsTheirFirstScanOfAllShowedThem()
    {
        var march = new DateTimeOffset(2026, 3, 20, 15, 0, 0, TimeSpan.Zero);
        var april = new DateTimeOffset(2026, 4, 2, 15, 0, 0, TimeSpan.Zero);
        var may = new DateTimeOffset(2026, 5, 4, 15, 0, 0, TimeSpan.Zero);
        var junePut = new DateOnly(2026, 6, 19);
        await SaveRunAsync(
            Candidate("PSRG", 40m, MayExpiry, march),
            Candidate("PSRG", 40m, MayExpiry, april),
            Candidate("PSRG", 41m, MayExpiry, april),
            Candidate("PSRG", 42m, junePut, may));

        var view = await MeasureAsync("PSRG", new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 30));

        // In April: two scans (the 40 again and the 41); only the 41 was first scanned in April.
        view.Picks.Candidates.Should().Be(2);
        view.Picks.Puts.Should().Be(1);

        var march40 = await MeasureAsync("PSRG", new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31));
        march40.Picks.Candidates.Should().Be(1);
        march40.Picks.Puts.Should().Be(1);

        var may42 = await MeasureAsync("PSRG", new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 31));
        may42.Picks.Puts.Should().Be(1);
        may42.Picks.Candidates.Should().Be(1);
    }

    // UC-3: the range runs to the end of its last New York date, so a put first scanned that afternoon is in it.
    [Fact]
    public async Task Measure_ShouldKeepAPutFirstScannedOnTheLastDateOfTheRange()
    {
        // 15:00 New York on 2026-04-30, the range's last date, and 10:00 on 2026-05-01, the day after it.
        await SaveRunAsync(
            Candidate("LSTD", 40m, MayExpiry, new DateTimeOffset(2026, 4, 30, 19, 0, 0, TimeSpan.Zero)),
            Candidate("LSTD", 41m, MayExpiry, new DateTimeOffset(2026, 5, 1, 14, 0, 0, TimeSpan.Zero)));

        var view = await MeasureAsync("LSTD", new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 30));

        view.Picks.Candidates.Should().Be(1);
        view.Picks.Puts.Should().Be(1);
    }

    // FR-17: the freshness shown is that of the paths with days; an empty path read nothing, so it adds no label.
    [Fact]
    public async Task Measure_ShouldShowNoFreshnessForAnEmptyPath()
    {
        var withDays = Candidate("EMPT", 40m, MayExpiry, Quoted);
        var empty = Candidate("EMPT", 41m, MayExpiry, Quoted);
        await SaveRunAsync(withDays, empty);
        await using (var write = database.NewContext())
        {
            write.Add(Seed.Path(withDays));
            var nothing = Seed.Path(empty);
            nothing.Freshness = DataFreshness.Delayed;
            nothing.DayCount = 0;
            nothing.DaysJson = "[]";
            write.Add(nothing);
            await write.SaveChangesAsync();
        }

        var view = await MeasureAsync("EMPT");

        view.Freshness.Should().Equal(DataFreshness.Simulated);
    }

    // FR-17: a path is as live as the least live of the underlying's bars and the put's own bars.
    [Fact]
    public async Task ReadDue_ShouldStoreThePutsOwnBarsFreshness_WhenTheyAreLessLiveThanTheUnderlyings()
    {
        // STRK is a synthetic ticker no other test here reads.
        var strike = await StrikeBelowAsync("STRK");
        await SaveRunAsync(Candidate("STRK", strike, MayExpiry, Quoted));

        await ReadPathsAsync(new Restamped(new OnlyMarket("STRK", Market()), stock: Freshness.Live, option: Freshness.Delayed));

        var path = await PathAsync("STRK", strike);
        path!.DayCount.Should().BeGreaterThan(0);
        path.Freshness.Should().Be(DataFreshness.Delayed);
    }

    // NFR-3: one pass reads at most its limit of due puts, earliest first, so a backlog stays inside the provider's rate
    // limit; the rest wait for the next pass.
    [Fact]
    public async Task ReadDue_ShouldReadNoMoreThanItsLimit_AndTheRestOnTheNextPass()
    {
        // WHLX is a synthetic ticker no other test here reads. Its three puts expired in March 2020, years before any
        // other test's, and the clock is set so that only they are due.
        var clock = new FixedClock(new DateTimeOffset(2020, 5, 1, 15, 30, 0, TimeSpan.Zero));
        var quoted = new DateTimeOffset(2020, 2, 10, 15, 0, 0, TimeSpan.Zero);
        var expiry = new DateOnly(2020, 3, 20);
        var run = Seed.ScanRun(Seed.RuleSet(), quoted.AddMinutes(-2));
        foreach (var strike in new[] { 40m, 41m, 42m })
        {
            run.Candidates.Add(Candidate("WHLX", strike, expiry, quoted));
        }

        await using (var write = database.NewContext())
        {
            write.Add(run);
            await write.SaveChangesAsync();
        }

        async Task<List<decimal>> StoredAsync()
        {
            await using var read = database.NewContext();
            return await read.PutPaths.Where(p => p.Underlying == "WHLX" && p.Expiry == expiry)
                .OrderBy(p => p.Strike).Select(p => p.Strike).ToListAsync();
        }

        await using var db = database.NewContext();
        var reader = new PutPathReader(db, new OnlyMarket("WHLX", Market()), clock, NullLogger<PutPathReader>.Instance);

        (await reader.ReadDueAsync(2, CancellationToken.None)).Should().Be((2, 1));
        (await StoredAsync()).Should().Equal(40m, 41m);

        (await reader.ReadDueAsync(2, CancellationToken.None)).Should().Be((1, 0));
        (await StoredAsync()).Should().Equal(40m, 41m, 42m);
    }

    // The count the job logs: a put stops waiting once its last empty read is stored.
    [Fact]
    public async Task ReadDue_ShouldStopCountingAPutAsWaiting_AfterItsLastEmptyRead()
    {
        // RDGU is no synthetic ticker, so it never has bars. Its put expired in March 2019, before any other test's,
        // and the clock is set so that only it is due.
        var clock = new DateTimeOffset(2019, 5, 1, 15, 30, 0, TimeSpan.Zero);
        var quoted = new DateTimeOffset(2019, 2, 11, 15, 0, 0, TimeSpan.Zero);
        var run = Seed.ScanRun(Seed.RuleSet(), quoted.AddMinutes(-2));
        run.Candidates.Add(Candidate("RDGU", 40m, new DateOnly(2019, 3, 15), quoted));
        await using (var write = database.NewContext())
        {
            write.Add(run);
            await write.SaveChangesAsync();
        }

        async Task<(int Read, int Waiting)> PassAsync(int day)
        {
            await using var db = database.NewContext();
            return await new PutPathReader(
                    db, new OnlyMarket("RDGU", Market(), empty: true), new FixedClock(clock.AddDays(day)), NullLogger<PutPathReader>.Instance)
                .ReadDueAsync(10, CancellationToken.None);
        }

        (await PassAsync(0)).Should().Be((0, 1));
        (await PassAsync(1)).Should().Be((0, 1));
        (await PassAsync(2)).Should().Be((0, 0), "its third empty read is its last");
        (await PassAsync(3)).Should().Be((0, 0));
    }

    // NFR-3: a put the provider cannot read now is skipped, logged by kind, and read on the next pass.
    [Fact]
    public async Task ReadDue_ShouldSkipAPutTheProviderCannotRead_AndReadItOnTheNextPass()
    {
        // TYRL is a synthetic ticker no other test here reads.
        var strike = await StrikeBelowAsync("TYRL");
        await SaveRunAsync(Candidate("TYRL", strike, MayExpiry, Quoted));

        await ReadPathsAsync(new OnlyMarket("TYRL", Market(), fail: true));
        (await PathAsync("TYRL", strike)).Should().BeNull();

        await ReadPathsAsync(new OnlyMarket("TYRL", Market()));
        var path = await PathAsync("TYRL", strike);
        path.Should().NotBeNull();
        path!.Reads.Should().Be(1);
        path.DayCount.Should().BeGreaterThan(0).And.Be(HistoryService.Days(path.DaysJson).Count);
    }

    // FR-12, T-10: a read with no bars is kept empty and read again a day later, up to MaxReads reads, then left.
    [Fact]
    public async Task ReadDue_ShouldReadAnEmptyPathAgainADayLater_UpToItsLastRead()
    {
        // WAYN is a synthetic ticker no other test here reads; RDEM is no synthetic ticker, so it never has bars.
        var strike = await StrikeBelowAsync("WAYN");
        await SaveRunAsync(Candidate("RDEM", 40m, MayExpiry, Quoted), Candidate("WAYN", strike, MayExpiry, Quoted));
        var empty = new OnlyMarket("RDEM", Market(), empty: true);

        await ReadPathsAsync(empty, Clock);
        await ReadPathsAsync(empty, new FixedClock(Clock.GetUtcNow().AddHours(23)));
        (await PathAsync("RDEM", 40m))!.Reads.Should().Be(1, "it is not read again within a day");

        await ReadPathsAsync(empty, new FixedClock(Clock.GetUtcNow().AddDays(1)));
        await ReadPathsAsync(empty, new FixedClock(Clock.GetUtcNow().AddDays(2)));
        await ReadPathsAsync(empty, new FixedClock(Clock.GetUtcNow().AddDays(3)));
        var path = await PathAsync("RDEM", 40m);
        path!.Reads.Should().Be(PutPathReader.MaxReads);
        path.DayCount.Should().Be(0);
        path.DaysJson.Should().Be("[]");

        // One empty read, then the provider has the bars: the path is filled in place.
        await ReadPathsAsync(new OnlyMarket("WAYN", Market(), empty: true), Clock);
        await ReadPathsAsync(new OnlyMarket("WAYN", Market()), new FixedClock(Clock.GetUtcNow().AddDays(1)));
        var filled = await PathAsync("WAYN", strike);
        filled!.Reads.Should().Be(2);
        filled.DayCount.Should().BeGreaterThan(0);
        filled.ReadAt.Should().Be(Clock.GetUtcNow().AddDays(1));

        // A path with days is never read again.
        await ReadPathsAsync(new OnlyMarket("WAYN", Market()), new FixedClock(Clock.GetUtcNow().AddDays(3)));
        (await PathAsync("WAYN", strike))!.Reads.Should().Be(2);
    }

    // Another market's bars with their freshness set: the underlying's to `stock`, the put's own to `option`.
    private sealed class Restamped(IMarketDataProvider market, Freshness stock, Freshness option) : IMarketDataProvider
    {
        public Task<IReadOnlyList<OptionableAsset>> GetOptionableAssetsAsync(CancellationToken cancellationToken) =>
            market.GetOptionableAssetsAsync(cancellationToken);

        public Task<StockQuote> GetLatestStockQuoteAsync(Ticker ticker, CancellationToken cancellationToken) =>
            market.GetLatestStockQuoteAsync(ticker, cancellationToken);

        public async Task<IReadOnlyList<DailyBar>> GetDailyBarsAsync(
            Ticker ticker, DateOnly firstDate, DateOnly lastDate, CancellationToken cancellationToken) =>
            [.. (await market.GetDailyBarsAsync(ticker, firstDate, lastDate, cancellationToken))
                .Select(b => b with { Provenance = b.Provenance with { Freshness = stock } })];

        public Task<IReadOnlyList<OptionChainEntry>> GetOptionChainAsync(
            Ticker underlying, DateOnly expiry, CancellationToken cancellationToken) =>
            market.GetOptionChainAsync(underlying, expiry, cancellationToken);

        public Task<IReadOnlyList<OptionContract>> GetOptionContractsAsync(Ticker underlying, DateOnly firstExpiry,
            DateOnly lastExpiry, CancellationToken cancellationToken) =>
            market.GetOptionContractsAsync(underlying, firstExpiry, lastExpiry, cancellationToken);

        public async Task<IReadOnlyList<OptionBar>> GetOptionBarsAsync(
            OptionSymbol contract, DateOnly firstDate, DateOnly lastDate, CancellationToken cancellationToken) =>
            [.. (await market.GetOptionBarsAsync(contract, firstDate, lastDate, cancellationToken))
                .Select(b => b with { Provenance = b.Provenance with { Freshness = option } })];

        public Task<IReadOnlyList<MarketSession>> GetMarketCalendarAsync(DateOnly firstDate, DateOnly lastDate,
            CancellationToken cancellationToken) => market.GetMarketCalendarAsync(firstDate, lastDate, cancellationToken);

        public Task<CorporateActions> GetCorporateActionsAsync(
            Ticker ticker, DateOnly firstDate, DateOnly lastDate, CancellationToken cancellationToken) =>
            market.GetCorporateActionsAsync(ticker, firstDate, lastDate, cancellationToken);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // The synthetic market for one ticker only, so a pass of the reader leaves every other test's puts unread; for that
    // ticker it can fail every call, or answer with no bars.
    private sealed class OnlyMarket(string ticker, IMarketDataProvider market, bool fail = false, bool empty = false) : IMarketDataProvider
    {
        private bool Mine(string underlying)
        {
            if (underlying != ticker)
            {
                throw new MarketDataException(MarketDataErrorKind.Unavailable, "Unavailable: another test's ticker.");
            }

            return fail ? throw new MarketDataException(MarketDataErrorKind.Unavailable, "Unavailable: synthetic failure.") : true;
        }

        public Task<IReadOnlyList<OptionableAsset>> GetOptionableAssetsAsync(CancellationToken cancellationToken) =>
            market.GetOptionableAssetsAsync(cancellationToken);

        public Task<StockQuote> GetLatestStockQuoteAsync(Ticker ticker, CancellationToken cancellationToken) =>
            market.GetLatestStockQuoteAsync(ticker, cancellationToken);

        public async Task<IReadOnlyList<DailyBar>> GetDailyBarsAsync(
            Ticker ticker, DateOnly firstDate, DateOnly lastDate, CancellationToken cancellationToken) =>
            Mine(ticker.Value) && empty ? [] : await market.GetDailyBarsAsync(ticker, firstDate, lastDate, cancellationToken);

        public Task<IReadOnlyList<OptionChainEntry>> GetOptionChainAsync(
            Ticker underlying, DateOnly expiry, CancellationToken cancellationToken) =>
            market.GetOptionChainAsync(underlying, expiry, cancellationToken);

        public Task<IReadOnlyList<OptionContract>> GetOptionContractsAsync(Ticker underlying, DateOnly firstExpiry,
            DateOnly lastExpiry, CancellationToken cancellationToken) =>
            market.GetOptionContractsAsync(underlying, firstExpiry, lastExpiry, cancellationToken);

        public async Task<IReadOnlyList<OptionBar>> GetOptionBarsAsync(
            OptionSymbol contract, DateOnly firstDate, DateOnly lastDate, CancellationToken cancellationToken) =>
            Mine(contract.Root) && empty ? [] : await market.GetOptionBarsAsync(contract, firstDate, lastDate, cancellationToken);

        public Task<IReadOnlyList<MarketSession>> GetMarketCalendarAsync(DateOnly firstDate, DateOnly lastDate,
            CancellationToken cancellationToken) => market.GetMarketCalendarAsync(firstDate, lastDate, cancellationToken);

        public Task<CorporateActions> GetCorporateActionsAsync(
            Ticker ticker, DateOnly firstDate, DateOnly lastDate, CancellationToken cancellationToken) =>
            market.GetCorporateActionsAsync(ticker, firstDate, lastDate, cancellationToken);
    }
}
