using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Positions;

// reference: REQUIREMENTS.md FR-8.1–FR-8.4 (FR-8.2: integration tests cover a full cycle, a roll and a refused transition);
// The service against a real, migrated Postgres: legs are stored, read back in a new context, and refused
// sequences change nothing. Prices come from a stub, since market data is not what is under test.
[Collection(MigratedDatabaseGroup.Name)]
[Trait("Deployment", "None")]
public sealed class WheelCycleServiceTests(MigratedDatabaseFixture database)
{
    private static readonly DateTimeOffset Opened = new(2026, 3, 2, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly March20 = new(2026, 3, 20);
    private static readonly DateOnly April17 = new(2026, 4, 17);
    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 3, 10, 15, 0, 0, TimeSpan.Zero));

    private static WheelCycleService Service(WheelDbContext db) => new(db, new StubPrices(), Clock);

    private static OpenCycleRequest Put(string ticker) => new(
        ticker, null, null, new LegInput(LegKind.SellCashSecuredPut, Opened, 0.65m, 1, 110m, March20, 2.10m));

    private async Task<CycleView> OpenAsync(string ticker)
    {
        await using var db = database.NewContext();
        return await Service(db).OpenAsync(Put(ticker), CancellationToken.None);
    }

    private async Task<CycleView> RecordAsync(long cycleId, LegInput leg)
    {
        await using var db = database.NewContext();
        return await Service(db).RecordLegAsync(cycleId, leg, CancellationToken.None);
    }

    private async Task<CycleView> ReadAsync(long cycleId)
    {
        await using var db = database.NewContext();
        return await Service(db).GetAsync(cycleId, CancellationToken.None);
    }

    [Fact]
    public async Task Cycle_ShouldStoreEveryLegAndCloseWithItsRealizedProfit_WhenItRunsFromPutToCalledAway()
    {
        var cycle = await OpenAsync("FULL");

        await RecordAsync(cycle.Id, new LegInput(LegKind.Assignment, Opened.AddDays(18), 0m));
        await RecordAsync(cycle.Id, new LegInput(LegKind.SellCoveredCall, Opened.AddDays(19), 0.65m, 1, 115m, April17, 1.80m));
        await RecordAsync(cycle.Id, new LegInput(LegKind.CalledAway, Opened.AddDays(46), 0m));

        var read = await ReadAsync(cycle.Id);
        read.State.Should().Be(CycleState.Closed);
        read.ClosedAt.Should().Be(Opened.AddDays(46));
        read.RuleSet.Name.Should().Be(WheelCycleService.DefaultRuleSetName);
        read.Legs.Select(l => l.Kind).Should().Equal(
            LegKind.SellCashSecuredPut, LegKind.Assignment, LegKind.SellCoveredCall, LegKind.CalledAway);
        read.Legs[1].Strike.Should().Be(110m);
        read.Legs[1].ReplacesLegId.Should().Be(read.Legs[0].Id);
        read.Legs[3].ReplacesLegId.Should().Be(read.Legs[2].Id);
        read.Realized!.Profit.Should().Be(888.70m);
        read.Realized.ClosedBy.Should().Be(LegKind.CalledAway);
    }

    [Fact]
    public async Task Cycle_ShouldMoveTheOpenOptionAndItsCutoffs_WhenThePutIsRolled()
    {
        var cycle = await OpenAsync("ROLL");

        var rolled = await RecordAsync(
            cycle.Id, new LegInput(LegKind.Roll, Opened.AddDays(5), 1.30m, 1, 105m, April17, 2.50m, BuyBackPerShare: 3.00m));

        rolled.OpenOption.Should().Be(new OpenOptionView(OptionRight.Put, 105m, April17, 1, 2.50m, 38));
        rolled.NetPremium.Should().Be(209.35m - 51.30m);
        rolled.Cutoffs.Single(c => c.Level is not null && c.Kind == Core.Rules.CutoffKind.ProfitTake).Level.Should().Be(1.25m);
        (await ReadAsync(cycle.Id)).Legs[1].ReplacesLegId.Should().Be(rolled.Legs[0].Id);
    }

    [Fact]
    public async Task RecordLeg_ShouldRefuseAndStoreNothing_WhenACoveredCallIsSoldWithNoSharesHeld()
    {
        var cycle = await OpenAsync("REFUSED");
        await RecordAsync(cycle.Id, new LegInput(LegKind.Expire, Opened.AddDays(18), 0m));

        var act = () => RecordAsync(cycle.Id, new LegInput(LegKind.SellCoveredCall, Opened.AddDays(1), 0.65m, 1, 115m, April17, 1.80m));

        (await act.Should().ThrowAsync<PositionsException>()).Which.Errors["kind"]
            .Should().Equal("A covered call is sold while another option is open.");
        await using var db = database.NewContext();
        (await db.Legs.CountAsync(l => l.WheelCycleId == cycle.Id)).Should().Be(2);
    }

    [Fact]
    public async Task RecordLeg_ShouldRefuse_WhenTheCycleIsClosed()
    {
        var cycle = await OpenAsync("CLOSED");
        await RecordAsync(cycle.Id, new LegInput(LegKind.Expire, Opened.AddDays(18), 0m));

        var act = () => RecordAsync(cycle.Id, new LegInput(LegKind.SellCoveredCall, Opened.AddDays(19), 0.65m, 1, 115m, April17, 1.80m));

        (await act.Should().ThrowAsync<PositionsException>()).Which.Errors["kind"].Should().Equal("A leg follows the end of the cycle.");
    }

    [Fact]
    public async Task EditLeg_ShouldReplaceTheLegsKindAndReopenTheCycle_WhenAnExpiryWasReallyAnAssignment()
    {
        var cycle = await OpenAsync("EDIT");
        var expired = await RecordAsync(cycle.Id, new LegInput(LegKind.Expire, Opened.AddDays(18), 0m));

        await using (var db = database.NewContext())
        {
            await Service(db).EditLegAsync(cycle.Id, expired.Legs[1].Id, new LegInput(LegKind.Assignment, Opened.AddDays(18), 1m), CancellationToken.None);
        }

        var read = await ReadAsync(cycle.Id);
        read.State.Should().Be(CycleState.Open);
        read.ClosedAt.Should().BeNull();
        read.SharesHeld.Should().Be(100);
        read.Legs[1].Kind.Should().Be(LegKind.Assignment);
        read.Legs[1].Fees.Should().Be(1m);
    }

    [Fact]
    public async Task LinkScanCandidate_ShouldRefuse_WhenTheCandidateIsForAnotherTicker()
    {
        var cycle = await OpenAsync("LINK");
        long candidateId;
        await using (var db = database.NewContext())
        {
            var rules = await db.SavedRuleSets.SingleAsync(r => r.Id == cycle.RuleSet.Id);
            var candidate = Seed.Candidate("OTHER");
            var run = Seed.ScanRun(rules, Opened);
            run.Candidates.Add(candidate);
            db.ScanRuns.Add(run);
            await db.SaveChangesAsync();
            candidateId = candidate.Id;
        }

        await using var context = database.NewContext();
        var act = () => Service(context).LinkScanCandidateAsync(cycle.Id, candidateId, CancellationToken.None);

        (await act.Should().ThrowAsync<PositionsException>()).Which.Errors["scanCandidateId"]
            .Should().Equal("The scan candidate is for another ticker.");
    }

    [Fact]
    public async Task List_ShouldPageNewestFirst_WhenThereAreMoreCyclesThanTheLimit()
    {
        var first = await OpenAsync("PAGEA");
        var second = await OpenAsync("PAGEB");

        await using var db = database.NewContext();
        var page = await Service(db).ListAsync(CycleFilter.Open, 1, null, CancellationToken.None);
        var next = await Service(db).ListAsync(CycleFilter.Open, 1, page.NextCursor, CancellationToken.None);

        // The collection runs serially, so no other cycle is opened between the two: the second page must start
        // with the very next cycle, and a cursor that skipped one would show another.
        page.Items.Single().Id.Should().Be(second.Id);
        next.Items.Single().Id.Should().Be(first.Id);
    }

    [Fact]
    public async Task Cycle_ShouldCloseAtTheSalePriceAndReadTheSaleBack_WhenTheSharesAreSold()
    {
        var cycle = await OpenAsync("SOLDX");
        await RecordAsync(cycle.Id, new LegInput(LegKind.Assignment, Opened.AddDays(18), 0m));
        await RecordAsync(cycle.Id, new LegInput(LegKind.SharesSold, Opened.AddDays(30), 1.30m, SalePricePerShare: 108.40m));

        var read = await ReadAsync(cycle.Id);

        read.State.Should().Be(CycleState.Closed);
        read.Legs[^1].Kind.Should().Be(LegKind.SharesSold);
        read.Legs[^1].Strike.Should().Be(108.40m);
        read.Realized!.ClosedBy.Should().Be(LegKind.SharesSold);
        read.Realized.Profit.Should().Be(209.35m + 10_840m - 1.30m - 11_000m);
    }

    [Fact]
    public async Task Cycle_ShouldSellEveryShareHeld_WhenTwoContractsWereAssigned()
    {
        await using (var db = database.NewContext())
        {
            var opened = await Service(db).OpenAsync(
                Put("SOLD2") with { FirstLeg = new LegInput(LegKind.SellCashSecuredPut, Opened, 0.65m, 2, 110m, March20, 2.10m) },
                CancellationToken.None);
            await RecordAsync(opened.Id, Assignment);
            await RecordAsync(opened.Id, new LegInput(LegKind.SharesSold, Opened.AddDays(30), 1.30m, SalePricePerShare: 108.40m));

            var read = await ReadAsync(opened.Id);

            // 200 shares: the put's 420 less 0.65 in fees, the sale's 21,680 less 1.30, the shares' 22,000.
            read.Legs[^1].Contracts.Should().Be(2);
            read.Realized!.Profit.Should().Be(419.35m + 21_680m - 1.30m - 22_000m);
        }
    }

    [Fact]
    public async Task VoidCycle_ShouldLeaveNoRealizedProfit_WhenTheCycleWasClosed()
    {
        var cycle = await OpenAsync("VOIDCLS");
        (await RecordAsync(cycle.Id, new LegInput(LegKind.Expire, Opened.AddDays(18), 0m))).Realized.Should().NotBeNull();

        await using (var db = database.NewContext())
        {
            await Service(db).VoidCycleAsync(cycle.Id, null, CancellationToken.None);
        }

        var read = await ReadAsync(cycle.Id);
        read.State.Should().Be(CycleState.Void);
        read.Realized.Should().BeNull();
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(201, false)]
    public async Task VoidCycle_ShouldTakeAReasonOfAtMostTwoHundredCharacters(int length, bool taken)
    {
        var cycle = await OpenAsync(taken ? "REASONOK" : "REASONNO");
        await using var db = database.NewContext();

        var act = () => Service(db).VoidCycleAsync(cycle.Id, new string('x', length), CancellationToken.None);

        if (taken)
        {
            (await act()).VoidReason.Should().HaveLength(length);
        }
        else
        {
            (await act.Should().ThrowAsync<PositionsException>()).Which.Errors["reason"]
                .Should().Equal("The reason must be 200 characters or fewer.");
            (await ReadAsync(cycle.Id)).State.Should().Be(CycleState.Open);
        }
    }

    [Fact]
    public async Task LinkScanCandidate_ShouldRefuse_WhenTheCycleIsVoid()
    {
        var cycle = await OpenAsync("LINKVOID");
        await using var db = database.NewContext();
        await Service(db).VoidCycleAsync(cycle.Id, null, CancellationToken.None);

        var act = () => Service(db).LinkScanCandidateAsync(cycle.Id, null, CancellationToken.None);

        (await act.Should().ThrowAsync<PositionsException>()).Which.Errors["cycle"].Should().Equal("The cycle is void; restore it first.");
    }

    private static LegInput Assignment => new(LegKind.Assignment, Opened.AddDays(18), 0m);

    private static LegInput CoveredCall => new(LegKind.SellCoveredCall, Opened.AddDays(19), 0.65m, 1, 115m, April17, 1.80m);

    private async Task<IReadOnlyList<LegRevisionView>> RevisionsAsync(long cycleId, long legId)
    {
        await using var db = database.NewContext();
        return await Service(db).ListLegRevisionsAsync(cycleId, legId, CancellationToken.None);
    }

    [Fact]
    public async Task EditLeg_ShouldKeepTheLegsPriorTermsOnRecord_WhenALegIsCorrected()
    {
        var cycle = await OpenAsync("REVISE");
        var putId = cycle.Legs[0].Id;

        await using (var db = database.NewContext())
        {
            await Service(db).EditLegAsync(
                cycle.Id, putId, new LegInput(LegKind.SellCashSecuredPut, Opened, 0.65m, 1, 105m, March20, 1.40m), CancellationToken.None);
        }

        (await ReadAsync(cycle.Id)).Legs[0].Strike.Should().Be(105m);
        var revision = (await RevisionsAsync(cycle.Id, putId)).Single();
        revision.Change.Should().Be(LegChange.Edited);
        revision.ChangedAt.Should().Be(Clock.GetUtcNow());
        revision.Strike.Should().Be(110m);
        revision.PremiumPerShare.Should().Be(2.10m);
    }

    // An edit of the put resolves the later legs again: the assignment and the sale follow its contracts. Each keeps
    // the terms it had as an Adjusted revision, so no stored trade changes without a record.
    [Fact]
    public async Task EditLeg_ShouldKeepTheOtherLegsPriorTermsOnRecord_WhenTheEditChangesThem()
    {
        var cycle = await OpenAsync("ADJUST");
        await RecordAsync(cycle.Id, Assignment);
        var sold = await RecordAsync(cycle.Id, new LegInput(LegKind.SharesSold, Opened.AddDays(30), 1.30m, SalePricePerShare: 108.40m));
        var (putId, assignmentId, saleId) = (sold.Legs[0].Id, sold.Legs[1].Id, sold.Legs[2].Id);

        await using (var db = database.NewContext())
        {
            await Service(db).EditLegAsync(
                cycle.Id, putId, new LegInput(LegKind.SellCashSecuredPut, Opened, 0.65m, 2, 110m, March20, 2.10m), CancellationToken.None);
        }

        (await ReadAsync(cycle.Id)).Legs.Select(l => l.Contracts).Should().Equal(2, 2, 2);
        (await RevisionsAsync(cycle.Id, putId)).Should().ContainSingle().Which.Change.Should().Be(LegChange.Edited);
        foreach (var legId in new[] { assignmentId, saleId })
        {
            var revision = (await RevisionsAsync(cycle.Id, legId)).Should().ContainSingle().Which;
            revision.Change.Should().Be(LegChange.Adjusted);
            revision.Contracts.Should().Be(1);
        }
    }

    [Fact]
    public async Task EditLeg_ShouldAddNoRevisionToAnotherLeg_WhenTheEditLeavesItsTermsAsTheyWere()
    {
        var cycle = await OpenAsync("NOADJUST");
        var assigned = await RecordAsync(cycle.Id, Assignment);

        await using (var db = database.NewContext())
        {
            await Service(db).EditLegAsync(
                cycle.Id, assigned.Legs[0].Id, new LegInput(LegKind.SellCashSecuredPut, Opened, 0.65m, 1, 110m, March20, 2.25m), CancellationToken.None);
        }

        (await RevisionsAsync(cycle.Id, assigned.Legs[1].Id)).Should().BeEmpty();
    }

    // Voiding a roll puts the assignment back on the put the roll replaced, and restoring it moves the assignment
    // onto the rolled put again; each time the assignment keeps the terms it had as an Adjusted revision.
    [Fact]
    public async Task VoidAndRestoreLeg_ShouldKeepTheOtherLegsPriorTermsOnRecord_WhenTheyChangeThem()
    {
        var cycle = await OpenAsync("VOIDADJ");
        var rolled = await RecordAsync(
            cycle.Id, new LegInput(LegKind.Roll, Opened.AddDays(5), 1.30m, 1, 105m, April17, 2.50m, BuyBackPerShare: 3.00m));
        var assigned = await RecordAsync(cycle.Id, new LegInput(LegKind.Assignment, Opened.AddDays(40), 0m));
        var (rollId, assignmentId) = (rolled.Legs[1].Id, assigned.Legs[2].Id);
        assigned.Legs[2].Strike.Should().Be(105m);

        await using (var db = database.NewContext())
        {
            await Service(db).VoidLegAsync(cycle.Id, rollId, "Rolled in the paper account", CancellationToken.None);
        }

        var voided = await ReadAsync(cycle.Id);
        voided.Legs.Single(l => l.Id == assignmentId).Should().Match<LegView>(l => l.Strike == 110m && l.Expiry == March20);
        var adjusted = (await RevisionsAsync(cycle.Id, assignmentId)).Should().ContainSingle().Which;
        adjusted.Change.Should().Be(LegChange.Adjusted);
        (adjusted.Strike, adjusted.Expiry).Should().Be((105m, April17));

        await using (var db = database.NewContext())
        {
            await Service(db).RestoreLegAsync(cycle.Id, rollId, CancellationToken.None);
        }

        (await ReadAsync(cycle.Id)).Legs.Single(l => l.Id == assignmentId)
            .Should().Match<LegView>(l => l.Strike == 105m && l.Expiry == April17);
        var revisions = await RevisionsAsync(cycle.Id, assignmentId);
        revisions.Select(r => (r.Change, r.Strike, r.Expiry)).Should().Equal(
            (LegChange.Adjusted, 105m, April17), (LegChange.Adjusted, 110m, March20));
        (await RevisionsAsync(cycle.Id, rollId)).Select(r => r.Change).Should().Equal(LegChange.Voided, LegChange.Restored);
    }

    [Fact]
    public async Task VoidLeg_ShouldKeepTheLegListedButOutOfTheCycle_WhenAnExpiryWasEnteredByMistake()
    {
        var cycle = await OpenAsync("VOIDLEG");
        var expired = await RecordAsync(cycle.Id, new LegInput(LegKind.Expire, Opened.AddDays(18), 0m));
        var expiryId = expired.Legs[1].Id;

        await using (var db = database.NewContext())
        {
            await Service(db).VoidLegAsync(cycle.Id, expiryId, "Entered by mistake", CancellationToken.None);
        }

        var read = await ReadAsync(cycle.Id);
        read.State.Should().Be(CycleState.Open);
        read.ClosedAt.Should().BeNull();
        read.Legs.Should().HaveCount(2);
        read.Legs[1].VoidedAt.Should().Be(Clock.GetUtcNow());
        read.Legs[1].VoidReason.Should().Be("Entered by mistake");
        (await RevisionsAsync(cycle.Id, expiryId)).Single().Change.Should().Be(LegChange.Voided);
    }

    [Fact]
    public async Task RestoreLeg_ShouldPutTheLegBackIntoTheCycle_WhenAVoidLegIsRestored()
    {
        var cycle = await OpenAsync("RESTORE");
        var expired = await RecordAsync(cycle.Id, new LegInput(LegKind.Expire, Opened.AddDays(18), 0m));
        var expiryId = expired.Legs[1].Id;
        await using (var db = database.NewContext())
        {
            await Service(db).VoidLegAsync(cycle.Id, expiryId, null, CancellationToken.None);
        }

        await using (var db = database.NewContext())
        {
            await Service(db).RestoreLegAsync(cycle.Id, expiryId, CancellationToken.None);
        }

        var read = await ReadAsync(cycle.Id);
        read.State.Should().Be(CycleState.Closed);
        read.Legs[1].VoidedAt.Should().BeNull();
        (await RevisionsAsync(cycle.Id, expiryId)).Select(r => r.Change).Should().Equal(LegChange.Voided, LegChange.Restored);
    }

    [Fact]
    public async Task VoidLeg_ShouldRefuseAndChangeNothing_WhenALaterLegNeedsTheLeg()
    {
        var cycle = await OpenAsync("NEEDED");
        var assigned = await RecordAsync(cycle.Id, Assignment);
        await RecordAsync(cycle.Id, CoveredCall);

        await using var db = database.NewContext();
        var act = () => Service(db).VoidLegAsync(cycle.Id, assigned.Legs[1].Id, null, CancellationToken.None);

        (await act.Should().ThrowAsync<PositionsException>()).Which.Errors["legs"]
            .Should().Equal("Leg 2 (covered call): A covered call is sold while another option is open.");
        (await ReadAsync(cycle.Id)).Legs.Should().OnlyContain(l => l.VoidedAt == null);
    }

    [Fact]
    public async Task VoidLeg_ShouldRefuse_WhenItIsTheCyclesOnlyLeg()
    {
        var cycle = await OpenAsync("ONLYLEG");

        await using var db = database.NewContext();
        var act = () => Service(db).VoidLegAsync(cycle.Id, cycle.Legs[0].Id, null, CancellationToken.None);

        (await act.Should().ThrowAsync<PositionsException>()).Which.Errors["legs"]
            .Should().Equal("A cycle keeps at least one leg; void the cycle instead.");
    }

    [Fact]
    public async Task EditLeg_ShouldRefuse_WhenTheLegIsVoid()
    {
        var cycle = await OpenAsync("EDITVOID");
        var expired = await RecordAsync(cycle.Id, new LegInput(LegKind.Expire, Opened.AddDays(18), 0m));
        await using var db = database.NewContext();
        await Service(db).VoidLegAsync(cycle.Id, expired.Legs[1].Id, null, CancellationToken.None);

        var act = () => Service(db).EditLegAsync(cycle.Id, expired.Legs[1].Id, Assignment, CancellationToken.None);

        (await act.Should().ThrowAsync<PositionsException>()).Which.Errors["leg"]
            .Should().Equal("The leg is void; restore it before editing it.");
    }

    [Fact]
    public async Task VoidCycle_ShouldListTheCycleOnlyAsVoidAndTakeNoLeg_UntilItIsRestored()
    {
        var cycle = await OpenAsync("VOIDCYC");

        await using (var db = database.NewContext())
        {
            (await Service(db).VoidCycleAsync(cycle.Id, "Never traded", CancellationToken.None)).State.Should().Be(CycleState.Void);
        }

        await using (var db = database.NewContext())
        {
            // A page of one starting just above the cycle holds the cycle when the filter keeps it, and none older.
            var service = Service(db);
            async Task<IReadOnlyList<CycleView>> At(CycleFilter filter) =>
                (await service.ListAsync(filter, 1, cycle.Id + 1, CancellationToken.None)).Items;
            (await At(CycleFilter.Open)).Should().NotContain(c => c.Id == cycle.Id);
            (await At(CycleFilter.Void)).Should().ContainSingle(c => c.Id == cycle.Id).Which.VoidReason.Should().Be("Never traded");
            (await At(CycleFilter.All)).Should().ContainSingle(c => c.Id == cycle.Id);
        }

        var act = () => RecordAsync(cycle.Id, Assignment);
        (await act.Should().ThrowAsync<PositionsException>()).Which.Errors["cycle"].Should().Equal("The cycle is void; restore it first.");

        await using (var db = database.NewContext())
        {
            (await Service(db).RestoreCycleAsync(cycle.Id, CancellationToken.None)).State.Should().Be(CycleState.Open);
        }

        (await RecordAsync(cycle.Id, Assignment)).SharesHeld.Should().Be(100);
    }

    // Every void and restore of a cycle is kept, oldest first; one that changes nothing adds no entry.
    [Fact]
    public async Task ListCycleRevisions_ShouldKeepEachVoidAndRestore_WhenTheCycleIsVoidedAndRestored()
    {
        var cycle = await OpenAsync("CYCHIST");

        await using (var db = database.NewContext())
        {
            (await Service(db).ListCycleRevisionsAsync(cycle.Id, CancellationToken.None)).Should().BeEmpty();
        }

        await using (var db = database.NewContext())
        {
            await Service(db).VoidCycleAsync(cycle.Id, "Entered twice", CancellationToken.None);
        }

        await using (var db = database.NewContext())
        {
            // Already void, and restoring a cycle that counts: neither changes anything, so neither is kept.
            await Service(db).VoidCycleAsync(cycle.Id, "Again", CancellationToken.None);
        }

        await using (var db = database.NewContext())
        {
            await Service(db).RestoreCycleAsync(cycle.Id, CancellationToken.None);
            await Service(db).RestoreCycleAsync(cycle.Id, CancellationToken.None);
        }

        await using (var db = database.NewContext())
        {
            await Service(db).VoidCycleAsync(cycle.Id, null, CancellationToken.None);
        }

        await using var read = database.NewContext();
        var history = await Service(read).ListCycleRevisionsAsync(cycle.Id, CancellationToken.None);
        history.Select(h => (h.Change, h.Reason)).Should().Equal(
            (CycleChange.Voided, "Entered twice"),
            (CycleChange.Restored, (string?)"Entered twice"),
            (CycleChange.Voided, (string?)null));
        history.Should().OnlyContain(h => h.ChangedAt == Clock.GetUtcNow());
        history.Select(h => h.Id).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task ListCycleRevisions_ShouldBeNotFound_WhenNoCycleHasTheId()
    {
        await using var db = database.NewContext();
        var act = () => Service(db).ListCycleRevisionsAsync(long.MaxValue, CancellationToken.None);

        (await act.Should().ThrowAsync<PositionsException>()).Which.Failure.Should().Be(PositionsFailure.NotFound);
    }

    [Fact]
    public async Task RecordLeg_ShouldWaitForTheCycleRow_WhenAnotherTransactionHoldsIt()
    {
        var cycle = await OpenAsync("LOCKWAIT");
        await RecordAsync(cycle.Id, Assignment);

        // FOR NO KEY UPDATE conflicts with the service's FOR UPDATE but not with the key-share lock the new leg's
        // foreign key takes, so only the service's own row lock makes the write wait.
        await using var holder = database.NewContext();
        await using var transaction = await holder.Database.BeginTransactionAsync();
        await holder.Database.ExecuteSqlAsync($"""SELECT 1 FROM "WheelCycle" WHERE "Id" = {cycle.Id} FOR NO KEY UPDATE""");

        var write = RecordAsync(cycle.Id, CoveredCall);
        var first = await Task.WhenAny(write, Task.Delay(TimeSpan.FromMilliseconds(750)));

        // Without the service's row lock the write would not wait for the holder, and would finish first.
        first.Should().NotBeSameAs(write);
        await transaction.CommitAsync();
        (await write).Legs.Should().HaveCount(3);
    }

    [Fact]
    public async Task LinkScanCandidate_ShouldWaitForTheCycleRow_WhenAnotherTransactionHoldsIt()
    {
        var cycle = await OpenAsync("LINKWAIT");

        // While a void holds the cycle's row, a link must wait for it, and then find the cycle void.
        await using var holder = database.NewContext();
        await using var transaction = await holder.Database.BeginTransactionAsync();
        await holder.Database.ExecuteSqlAsync($"""SELECT 1 FROM "WheelCycle" WHERE "Id" = {cycle.Id} FOR NO KEY UPDATE""");
        await holder.Database.ExecuteSqlAsync(
            $"""UPDATE "WheelCycle" SET "VoidedAt" = {Clock.GetUtcNow()} WHERE "Id" = {cycle.Id}""");

        await using var db = database.NewContext();
        var link = Service(db).LinkScanCandidateAsync(cycle.Id, null, CancellationToken.None);
        var first = await Task.WhenAny(link, Task.Delay(TimeSpan.FromMilliseconds(750)));

        // Without the row lock the link would read the cycle as it was before the void, and finish first.
        first.Should().NotBeSameAs(link);
        await transaction.CommitAsync();
        (await FluentActions.Awaiting(() => link).Should().ThrowAsync<PositionsException>())
            .Which.Errors["cycle"].Should().Equal("The cycle is void; restore it first.");
    }

    [Fact]
    public async Task RecordLeg_ShouldStoreOnlyOne_WhenTwoCoveredCallsAreRecordedAtOnce()
    {
        var cycle = await OpenAsync("LOCKRACE");
        await RecordAsync(cycle.Id, Assignment);

        Task<CycleView> a, b;
        await using (var holder = database.NewContext())
        {
            // Both writes queue behind one holder, so they reach the cycle as close together as they can.
            await using var transaction = await holder.Database.BeginTransactionAsync();
            await holder.Database.ExecuteSqlAsync($"""SELECT 1 FROM "WheelCycle" WHERE "Id" = {cycle.Id} FOR UPDATE""");
            a = RecordAsync(cycle.Id, CoveredCall);
            b = RecordAsync(cycle.Id, CoveredCall);
            await Task.Delay(TimeSpan.FromMilliseconds(250));
            await transaction.CommitAsync();
        }

        var outcomes = await Task.WhenAll(Settle(a), Settle(b));

        outcomes.Count(o => o is null).Should().Be(1);
        outcomes.OfType<PositionsException>().Single().Errors["kind"]
            .Should().Equal("A covered call is sold while another option is open.");
        await using var db = database.NewContext();
        (await db.Legs.CountAsync(l => l.WheelCycleId == cycle.Id)).Should().Be(3);
    }

    private static async Task<Exception?> Settle(Task task)
    {
        try
        {
            await task;
            return null;
        }
        catch (PositionsException e)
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
