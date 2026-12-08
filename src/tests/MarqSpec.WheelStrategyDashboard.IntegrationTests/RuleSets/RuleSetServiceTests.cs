using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.RuleSets;
using MarqSpec.WheelStrategyDashboard.Core.Scanning;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.RuleSets;

// reference: REQUIREMENTS.md FR-26; D-30;
// The rule-set service against a real, migrated Postgres, with the positions, scan and backtest services that use
// what it saves: an edit saves the next version and leaves every record on the version it used. The database is
// shared with the other tests, so the Default rule set is never changed here, only refused.
[Collection(MigratedDatabaseGroup.Name)]
[Trait("Deployment", "None")]
public sealed class RuleSetServiceTests(MigratedDatabaseFixture database)
{
    private static readonly DateTimeOffset Opened = new(2026, 3, 2, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly March20 = new(2026, 3, 20);
    private static readonly DateOnly April17 = new(2026, 4, 17);
    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 3, 10, 15, 0, 0, TimeSpan.Zero));

    private static readonly RuleSet Original = RuleSet.Default with
    {
        Entry = RuleSet.Default.Entry with { MinDelta = 0.15m, MaxDelta = 0.25m },
        Cutoffs = RuleSet.Default.Cutoffs with { ProfitTakePercent = 60m, StopLossMultiple = 3m },
    };

    private static readonly RuleSet Edited = RuleSet.Default with
    {
        Entry = RuleSet.Default.Entry with { MinDelta = 0.25m, MaxDelta = 0.35m },
        Cutoffs = RuleSet.Default.Cutoffs with { ProfitTakePercent = 40m, StopLossMultiple = 1.5m },
    };

    private static string Unique(string name) => $"{name} {Guid.NewGuid():N}";

    private async Task<T> WithAsync<T>(Func<WheelDbContext, Task<T>> act)
    {
        await using var db = database.NewContext();
        return await act(db);
    }

    private Task<RuleSetView> CreateAsync(string name, RuleSet rules) =>
        WithAsync(db => new RuleSetService(db, Clock).CreateAsync(new RuleSetInput(name, rules), CancellationToken.None));

    private Task<RuleSetView> EditAsync(long id, string name, RuleSet rules) =>
        WithAsync(db => new RuleSetService(db, Clock).EditAsync(id, new RuleSetInput(name, rules), CancellationToken.None));

    private Task<RuleSetView> ArchiveAsync(long id) =>
        WithAsync(db => new RuleSetService(db, Clock).ArchiveAsync(id, CancellationToken.None));

    private Task<IReadOnlyList<RuleSetView>> ListAsync(bool includeArchived) =>
        WithAsync(db => new RuleSetService(db, Clock).ListAsync(includeArchived, CancellationToken.None));

    private static WheelCycleService Cycles(WheelDbContext db) => new(db, new StubPrices(), Clock);

    private static OpenCycleRequest Put(string ticker, long? ruleSetId) => new(
        ticker, ruleSetId, null, new LegInput(LegKind.SellCashSecuredPut, Opened, 0.65m, 1, 110m, March20, 2.10m));

    private Task<CycleView> OpenAsync(string ticker, long? ruleSetId) =>
        WithAsync(db => Cycles(db).OpenAsync(Put(ticker, ruleSetId), CancellationToken.None));

    private Task<CycleView> RecordAsync(long cycleId, LegInput leg) =>
        WithAsync(db => Cycles(db).RecordLegAsync(cycleId, leg, CancellationToken.None));

    private Task<CycleView> ReadAsync(long cycleId) =>
        WithAsync(db => Cycles(db).GetAsync(cycleId, CancellationToken.None));

    private static async Task<RuleSetException> RefusedAsync(Func<Task> act)
    {
        var refused = await act.Should().ThrowAsync<RuleSetException>();
        return refused.Which;
    }

    [Fact]
    public async Task Edit_ShouldSaveTheNextVersionAndKeepTheOneBefore_WhenTheRulesChange()
    {
        var first = await CreateAsync(Unique("Edit"), Original);

        var second = await EditAsync(first.Id, first.Name, Edited);

        second.Should().BeEquivalentTo(new { first.SetId, Version = 2, first.Name, Rules = Edited });
        second.Id.Should().NotBe(first.Id);
        var versions = await WithAsync(db => new RuleSetService(db, Clock).ListVersionsAsync(second.Id, CancellationToken.None));
        versions.Select(v => (v.Id, v.Version, v.Rules)).Should().Equal((first.Id, 1, Original), (second.Id, 2, Edited));
    }

    [Fact]
    public async Task Edit_ShouldSaveAVersionUnderTheNewName_WhenOnlyTheNameChanges()
    {
        var first = await CreateAsync(Unique("Rename"), Original);
        var renamed = Unique("Renamed");

        var second = await EditAsync(first.Id, renamed, Original);

        second.Version.Should().Be(2);
        second.Name.Should().Be(renamed);
        (await ListAsync(includeArchived: false)).Should().ContainSingle(r => r.SetId == first.SetId).Which.Name.Should().Be(renamed);
    }

    [Fact]
    public async Task Edit_ShouldSaveNothing_WhenNeitherTheNameNorTheRulesChange()
    {
        var first = await CreateAsync(Unique("Same"), Original);

        var same = await EditAsync(first.Id, $"  {first.Name} ", Original with { });

        same.Should().Be(first);
        var versions = await WithAsync(db => new RuleSetService(db, Clock).ListVersionsAsync(first.Id, CancellationToken.None));
        versions.Should().ContainSingle();
    }

    [Fact]
    public async Task Edit_ShouldRefuseWithAConflict_WhenTheVersionNamedHasSinceBeenEdited()
    {
        var first = await CreateAsync(Unique("Stale"), Original);
        await EditAsync(first.Id, first.Name, Edited);

        var refused = await RefusedAsync(() => EditAsync(first.Id, first.Name, Original));

        refused.Failure.Should().Be(RuleSetFailure.Conflict);
        refused.Message.Should().Be(RuleSetService.NotNewest);
    }

    [Fact]
    public async Task Edit_ShouldSaveOneVersionAndRefuseTheOther_WhenTwoEditsOfOneVersionRunAtOnce()
    {
        var first = await CreateAsync(Unique("Race"), Original);

        var outcomes = await Task.WhenAll(
            Settle(EditAsync(first.Id, first.Name, Edited)),
            Settle(EditAsync(first.Id, first.Name, Edited with { Cutoffs = Edited.Cutoffs with { RollAtDaysToExpiry = 10 } })));

        outcomes.Count(e => e is null).Should().Be(1);
        outcomes.Single(e => e is not null).Should().BeOfType<RuleSetException>()
            .Which.Failure.Should().Be(RuleSetFailure.Conflict);
        var versions = await WithAsync(db => new RuleSetService(db, Clock).ListVersionsAsync(first.Id, CancellationToken.None));
        versions.Select(v => v.Version).Should().Equal(1, 2);
    }

    [Fact]
    public async Task Create_ShouldRefuseTheName_WhenAnotherRuleSetHasItInAnyCase()
    {
        var first = await CreateAsync(Unique("Taken"), Original);

        var refused = await RefusedAsync(() => CreateAsync(first.Name.ToUpperInvariant(), Edited));

        refused.Errors.Should().ContainKey("name");
    }

    [Theory]
    [InlineData("Default")]
    [InlineData("default")]
    [InlineData("DEFAULT")]
    [InlineData("  Default ")]
    public async Task Create_ShouldRefuseTheName_WhenItIsTheDefaultRuleSetsInAnyCase(string name)
    {
        var refused = await RefusedAsync(() => CreateAsync(name, Original));

        refused.Failure.Should().Be(RuleSetFailure.Validation);
        refused.Errors.Should().ContainKey("name").WhoseValue.Should().Equal(RuleSetService.ReservedName);
    }

    [Fact]
    public async Task Edit_ShouldRefuseTheName_WhenARenameWouldTakeTheDefaultRuleSets()
    {
        var first = await CreateAsync(Unique("Taker"), Original);

        var refused = await RefusedAsync(() => EditAsync(first.Id, "default", Original));

        refused.Errors.Should().ContainKey("name").WhoseValue.Should().Equal(RuleSetService.ReservedName);
        var versions = await WithAsync(db => new RuleSetService(db, Clock).ListVersionsAsync(first.Id, CancellationToken.None));
        versions.Should().ContainSingle();
    }

    // No index refuses a second set of one name (a name is free again once a set is renamed), so only the lock keeps
    // two creates at once from both taking it.
    [Fact]
    public async Task Create_ShouldSaveOneAndRefuseTheRest_WhenCreatesOfOneNameRunAtOnce()
    {
        var name = Unique("Same time");

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Settle(CreateAsync(name, Original))));

        outcomes.Count(e => e is null).Should().Be(1);
        outcomes.Where(e => e is not null).Should().AllBeOfType<RuleSetException>()
            .Which.Should().OnlyContain(e => e.Errors.ContainsKey("name"));
        (await ListAsync(includeArchived: true)).Should().ContainSingle(r => r.Name == name);
    }

    // Each write waits while another holds the rule-set lock, so two writes never read the same newest version or
    // both find a name free. Held here from another connection for a second, then released.
    [Theory]
    [InlineData("create")]
    [InlineData("edit")]
    [InlineData("archive")]
    public async Task Write_ShouldWaitForTheRuleSetLock_WhenAnotherWriteHoldsIt(string write)
    {
        var first = await CreateAsync(Unique("Locked"), Original);
        Func<Task> act = write switch
        {
            "create" => () => CreateAsync(Unique("Locked"), Original),
            "edit" => () => EditAsync(first.Id, first.Name, Edited),
            _ => () => ArchiveAsync(first.Id),
        };

        await using var holder = database.NewContext();
        await using var transaction = await holder.Database.BeginTransactionAsync();
        await RuleSetLock.TakeAsync(holder, CancellationToken.None);
        var pending = act();
        var finished = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(1)));
        finished.Should().NotBeSameAs(pending, "the write waits for the lock another write holds");
        await transaction.CommitAsync();

        await pending.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Create_ShouldRefuseOnTheFieldNamed_WhenARuleIsOutOfBounds()
    {
        var refused = await RefusedAsync(() =>
            CreateAsync(Unique("Bounds"), Original with { Entry = Original.Entry with { MaxDelta = 1.5m } }));

        refused.Failure.Should().Be(RuleSetFailure.Validation);
        refused.Errors.Keys.Should().Equal("rules.entry.maxDelta");
    }

    [Fact]
    public async Task OpenCycle_ShouldKeepItsVersion_WhenTheRuleSetIsEditedAfterItOpened()
    {
        var first = await CreateAsync(Unique("Open"), Original);
        var cycle = await OpenAsync("KEEP", first.Id);

        var second = await EditAsync(first.Id, first.Name, Edited);

        var read = await ReadAsync(cycle.Id);
        read.State.Should().Be(CycleState.Open);
        read.RuleSet.Should().BeEquivalentTo(new { first.Id, Version = 1, Rules = Original });
        read.Cutoffs.Single(c => c.Kind == CutoffKind.StopLoss).Level.Should().Be(2.10m + (3m * 2.10m),
            "the stop is measured against the version the cycle opened with, 3 × premium, not the edit's 1.5 ×");
        second.Version.Should().Be(2);
    }

    [Fact]
    public async Task OpenCycle_ShouldTakeTheNewestVersion_WhenItNamesAVersionAnEditHasReplaced()
    {
        var first = await CreateAsync(Unique("Follow"), Original);
        var second = await EditAsync(first.Id, first.Name, Edited);

        var cycle = await OpenAsync("NEWV", first.Id);

        cycle.RuleSet.Id.Should().Be(second.Id);
        cycle.RuleSet.Rules.Should().Be(Edited);
    }

    [Fact]
    public async Task ClosedCycle_ShouldShowTheRulesItWasMeasuredWith_WhenTheRuleSetIsEditedAfterItClosed()
    {
        var first = await CreateAsync(Unique("Closed"), Original);
        var cycle = await OpenAsync("SHUT", first.Id);
        await RecordAsync(cycle.Id, new LegInput(LegKind.Assignment, Opened.AddDays(18), 0m));
        await RecordAsync(cycle.Id, new LegInput(LegKind.SellCoveredCall, Opened.AddDays(19), 0.65m, 1, 115m, April17, 1.80m));
        await RecordAsync(cycle.Id, new LegInput(LegKind.CalledAway, Opened.AddDays(46), 0m));

        await EditAsync(first.Id, Unique("Closed renamed"), Edited);

        var read = await ReadAsync(cycle.Id);
        read.State.Should().Be(CycleState.Closed);
        read.RuleSet.Should().BeEquivalentTo(new { first.Id, first.Name, Version = 1, Rules = Original });
    }

    [Fact]
    public async Task ScanRun_ShouldShowTheEntryRulesItChoseUnder_WhenTheRuleSetIsEditedAfterItRan()
    {
        var first = await CreateAsync(Unique("Scan"), Original);
        var filter = new ScanFilter { Version = ScanFilter.CurrentVersion, Cash = 50_000m, RuleSetId = first.Id };
        var runId = await WithAsync(async db =>
            (await Scans(db).StartAsync(filter, ScanTrigger.OnDemand, CancellationToken.None)).Id);

        await EditAsync(first.Id, Unique("Scan renamed"), Edited);

        var view = (await WithAsync(db => Scans(db).GetAsync(runId, CancellationToken.None)))!;
        view.RuleSetId.Should().Be(first.Id);
        view.RuleSetName.Should().Be(first.Name);
        view.EntryRules.Should().Be(Original.Entry);
    }

    [Fact]
    public async Task Archive_ShouldRefuseANewCycleScanAndBacktest_WhileWhatAlreadyUsesItKeepsWorking()
    {
        var first = await CreateAsync(Unique("Archive"), Original);
        var cycle = await OpenAsync("ARCH", first.Id);

        var archived = await ArchiveAsync(first.Id);

        archived.ArchivedAt.Should().Be(Clock.GetUtcNow());
        var refused = await ((Func<Task>)(() => OpenAsync("ARC2", first.Id))).Should().ThrowAsync<PositionsException>();
        refused.Which.Errors.Should().ContainKey("ruleSetId").WhoseValue.Should().Equal(SavedRuleSetQueries.Archived);
        var scanErrors = await WithAsync(db => Scans(db).ValidateAsync(
            new ScanFilter { Version = ScanFilter.CurrentVersion, Cash = 50_000m, RuleSetId = first.Id }, CancellationToken.None));
        scanErrors.Should().ContainKey("ruleSetId");
        var backtestErrors = await WithAsync(db => Backtests(db).ValidateAsync(
            new BacktestRequest(["SPY"], new DateOnly(2026, 1, 5), new DateOnly(2026, 2, 27), 100_000m, first.Id), CancellationToken.None));
        backtestErrors.Should().ContainKey("ruleSetId");

        var recorded = await RecordAsync(cycle.Id, new LegInput(LegKind.Assignment, Opened.AddDays(18), 0m));
        recorded.SharesHeld.Should().Be(100, "a cycle already on an archived rule set keeps taking legs");
        recorded.RuleSet.Id.Should().Be(first.Id);

        // The scheduled job repeats the filter it was saved with, and a backtest validated before the archive still
        // starts: both run on the archived set's newest version (D-30).
        var scheduled = await WithAsync(db => Scans(db).StartAsync(
            new ScanFilter { Version = ScanFilter.CurrentVersion, Cash = 50_000m, RuleSetId = first.Id }, ScanTrigger.Scheduled,
            CancellationToken.None));
        scheduled.SavedRuleSetId.Should().Be(first.Id, "a scheduled scan keeps running on a set archived since");
        var backtest = await WithAsync(db => Backtests(db).StartAsync(
            new BacktestRequest(["SPY"], new DateOnly(2026, 1, 5), new DateOnly(2026, 2, 27), 100_000m, first.Id), CancellationToken.None));
        backtest.SavedRuleSetId.Should().Be(first.Id, "a backtest that passed validation before the archive still starts");
    }

    [Fact]
    public async Task Archive_ShouldLeaveTheRuleSetOutOfTheListUnlessArchivedOnesAreAskedFor()
    {
        var first = await CreateAsync(Unique("Hidden"), Original);

        await ArchiveAsync(first.Id);
        var again = await ArchiveAsync(first.Id);

        again.ArchivedAt.Should().Be(Clock.GetUtcNow());
        (await ListAsync(includeArchived: false)).Should().NotContain(r => r.SetId == first.SetId);
        (await ListAsync(includeArchived: true)).Should().ContainSingle(r => r.SetId == first.SetId);
    }

    [Fact]
    public async Task Edit_ShouldRefuseWithAConflict_WhenTheRuleSetIsArchived()
    {
        var first = await CreateAsync(Unique("Frozen"), Original);
        await ArchiveAsync(first.Id);

        var refused = await RefusedAsync(() => EditAsync(first.Id, first.Name, Edited));

        refused.Failure.Should().Be(RuleSetFailure.Conflict);
        refused.Message.Should().Be(RuleSetService.IsArchived);
    }

    [Fact]
    public async Task DefaultRuleSet_ShouldRefuseARenameAndAnArchive_WhenItIsTheOneUsedWhenNoneIsNamed()
    {
        var cycle = await OpenAsync("DFLT", ruleSetId: null);
        var defaultId = cycle.RuleSet.Id;
        var newestDefault = (await ListAsync(includeArchived: false)).Single(r => r.Name == DefaultRuleSet.Name);

        var renamed = await RefusedAsync(() => EditAsync(newestDefault.Id, Unique("Not default"), newestDefault.Rules));
        var archived = await RefusedAsync(() => ArchiveAsync(newestDefault.Id));

        renamed.Errors.Should().ContainKey("name");
        archived.Failure.Should().Be(RuleSetFailure.Conflict);
        (await ListAsync(includeArchived: false)).Should().ContainSingle(r => r.Name == DefaultRuleSet.Name)
            .Which.Id.Should().Be(newestDefault.Id);
        defaultId.Should().Be(newestDefault.Id);
    }

    private static ScanService Scans(WheelDbContext db) =>
        new(db, new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions()), Clock), Clock, NullLogger<ScanService>.Instance);

    private static BacktestService Backtests(WheelDbContext db)
    {
        var market = new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions()), Clock);
        return new BacktestService(db, new BacktestDataLoader(db, market, Clock, NullLogger<BacktestDataLoader>.Instance),
            new BacktestDataSettings(StrikeBandPercent: 10m), Clock, NullLogger<BacktestService>.Instance);
    }

    private static async Task<Exception?> Settle(Task task)
    {
        try
        {
            await task;
            return null;
        }
        catch (RuleSetException e)
        {
            return e;
        }
    }

    private sealed class StubPrices : ICyclePrices
    {
        public Task<CyclePrices> GetAsync(CyclePriceRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(CyclePrices.None);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
