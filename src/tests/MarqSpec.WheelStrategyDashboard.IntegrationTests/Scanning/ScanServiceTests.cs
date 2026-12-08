using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Scanning;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Scanning;

// reference: REQUIREMENTS.md FR-1–FR-5;
// The scan service against a real, migrated Postgres and the synthetic market at a fixed clock: the cash budget's
// edge, an empty result and a run a rate limit stops, each stored and read back in a new context.
[Collection(MigratedDatabaseGroup.Name)]
[Trait("Deployment", "None")]
public sealed class ScanServiceTests(MigratedDatabaseFixture database)
{
    // Tuesday 2026-12-01, 10:30 in New York: in market hours.
    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 12, 1, 15, 30, 0, TimeSpan.Zero));

    // No waiting between rate-limit retries, so a test that hits the limit runs at once.
    private static readonly ScanOptions NoWait = ScanOptions.Default with
    {
        RateLimitBackoff = TimeSpan.Zero,
        MaxBackoff = TimeSpan.Zero,
    };

    private static SyntheticMarketDataProvider Market() =>
        new(Options.Create(new SyntheticMarketOptions()), Clock);

    private static ScanFilter Filter(decimal cash, decimal? minPrice = null, decimal? maxPrice = null) => new()
    {
        Version = ScanFilter.CurrentVersion,
        Cash = cash,
        MinSharePrice = minPrice,
        MaxSharePrice = maxPrice,
    };

    private async Task<ScanRunView> ScanAsync(ScanFilter filter, IMarketDataProvider? market = null)
    {
        long runId;
        await using (var db = database.NewContext())
        {
            var service = new ScanService(db, market ?? Market(), Clock, NullLogger<ScanService>.Instance, NoWait);
            runId = (await service.StartAsync(filter, ScanTrigger.OnDemand, CancellationToken.None)).Id;
        }

        await using (var db = database.NewContext())
        {
            var service = new ScanService(db, market ?? Market(), Clock, NullLogger<ScanService>.Instance, NoWait);
            await service.RunAsync(runId, CancellationToken.None);
        }

        await using var read = database.NewContext();
        return (await new ScanService(read, Market(), Clock, NullLogger<ScanService>.Instance).GetAsync(runId, CancellationToken.None))!;
    }

    [Fact]
    public async Task Run_ShouldReadEveryOptionableTickerAndStoreEachCandidate_WhenTheCashCoversThem()
    {
        var run = await ScanAsync(Filter(1_000_000m));

        run.Status.Should().Be(RunStatus.Complete);
        run.UniverseSize.Should().Be(8);
        run.TickersRead.Should().Be(8);
        run.StopReason.Should().BeNull();
        run.CompletedAt.Should().Be(Clock.GetUtcNow());
        run.RuleSetName.Should().Be(DefaultRuleSet.Name);
        run.Candidates.Should().NotBeEmpty();
        run.Candidates.Should().OnlyContain(c => c.Collateral == c.Strike * 100m && c.Freshness == DataFreshness.Simulated);
        run.Candidates.Select(c => c.Underlying).Should().OnlyHaveUniqueItems();
        run.Candidates.Should().BeInDescendingOrder(c => c.ProjectedAnnualizedReturn);
        run.Candidates.Should().OnlyContain(c => c.Dte >= run.EntryRules.MinDaysToExpiry && c.Dte <= run.EntryRules.MaxDaysToExpiry);
    }

    // FR-1: the scan considers only what the provider marks optionable. The provider still quotes the ticker it
    // leaves off the list, so only the list can keep it out. (Index options are not optionable assets at the
    // provider: the Alpaca adapter lists us_equity assets with options only.)
    [Fact]
    public async Task Run_ShouldListOnlyTickersTheProviderMarksOptionable_WhenTheProviderStillQuotesAnother()
    {
        var all = await Market().GetOptionableAssetsAsync(CancellationToken.None);
        var leftOff = all[0].Ticker.Value;

        var run = await ScanAsync(Filter(1_000_000m), new ShortListMarket(Market(), leftOff));

        run.UniverseSize.Should().Be(all.Count - 1);
        run.TickersRead.Should().Be(all.Count - 1);
        run.Candidates.Should().NotBeEmpty();
        run.Candidates.Select(c => c.Underlying).Should().NotContain(leftOff)
            .And.BeSubsetOf(all.Select(a => a.Ticker.Value));
    }

    [Fact]
    public async Task Run_ShouldStoreTheClosesAndLiquidityTheSparklinesNeed_WhenACandidateIsFound()
    {
        var run = await ScanAsync(Filter(1_000_000m));

        var candidate = run.Candidates[0];
        candidate.Closes.Should().HaveCount(ScanOptions.Default.Closes);
        candidate.Closes.Should().BeInAscendingOrder(p => p.Date);
        candidate.Closes[^1].Date.Should().BeOnOrBefore(DateOnly.FromDateTime(Clock.GetUtcNow().UtcDateTime));
        candidate.Liquidity.Should().NotBeEmpty();
        candidate.Liquidity[^1].OpenInterest.Should().Be(candidate.OpenInterest);
        candidate.Liquidity[^1].SpreadPercent.Should().Be(candidate.SpreadPercent);
    }

    // FR-2 at its edge: a put whose collateral is exactly the cash fits, and a cent less drops it.
    // FR-7: open interest and spread have no history at the vendor, so the liquidity series takes them from earlier
    // scans of the same put, one point per New York trading day (the newest scan that day), not per UTC day.
    [Fact]
    public async Task Run_ShouldTakeEarlierOpenInterestAndSpreadByNewYorkDay_WhenEarlierScansShowedThePut()
    {
        var first = (await ScanAsync(Filter(444_000m))).Candidates[0];
        await using (var db = database.NewContext())
        {
            var ruleSet = await db.SavedRuleSets.SingleAsync(r => r.Name == DefaultRuleSet.Name);
            var earlier = new ScanRun
            {
                StartedAt = new DateTimeOffset(2026, 11, 20, 15, 0, 0, TimeSpan.Zero),
                CompletedAt = new DateTimeOffset(2026, 11, 20, 15, 5, 0, TimeSpan.Zero),
                Status = RunStatus.Complete,
                CashBudget = 444_000m,
                FilterJson = ScanFilterDocument.Serialize(Filter(444_000m)),
                SavedRuleSetId = ruleSet.Id,
            };
            ScanCandidate Shown(DateTimeOffset at, int openInterest, decimal spread) => new()
            {
                Underlying = first.Underlying,
                UnderlyingPrice = first.UnderlyingPrice,
                Strike = first.Strike,
                Expiry = first.Expiry,
                Collateral = first.Collateral,
                OpenInterest = openInterest,
                SpreadPercent = spread,
                QuotedAt = at,
            };

            // 02:00 UTC on Nov 27 is 21:00 on Nov 26 in New York; 15:00 UTC on Nov 27 is 10:00 on Nov 27.
            earlier.Candidates.Add(Shown(new DateTimeOffset(2026, 11, 27, 2, 0, 0, TimeSpan.Zero), 111, 1.1m));
            earlier.Candidates.Add(Shown(new DateTimeOffset(2026, 11, 27, 15, 0, 0, TimeSpan.Zero), 222, 2.2m));
            // Two scans on Nov 25 in New York: the later one stands for the day.
            earlier.Candidates.Add(Shown(new DateTimeOffset(2026, 11, 25, 14, 0, 0, TimeSpan.Zero), 300, 3.0m));
            earlier.Candidates.Add(Shown(new DateTimeOffset(2026, 11, 25, 20, 0, 0, TimeSpan.Zero), 333, 3.3m));
            db.ScanRuns.Add(earlier);
            await db.SaveChangesAsync();
        }

        var again = (await ScanAsync(Filter(444_000m))).Candidates.Single(c => c.Underlying == first.Underlying);

        again.Strike.Should().Be(first.Strike);
        again.Expiry.Should().Be(first.Expiry);
        var byDay = again.Liquidity.ToDictionary(p => p.Date);
        byDay[new DateOnly(2026, 11, 26)].OpenInterest.Should().Be(111);
        byDay[new DateOnly(2026, 11, 26)].SpreadPercent.Should().Be(1.1m);
        byDay[new DateOnly(2026, 11, 27)].OpenInterest.Should().Be(222);
        byDay[new DateOnly(2026, 11, 27)].SpreadPercent.Should().Be(2.2m);
        byDay[new DateOnly(2026, 11, 25)].OpenInterest.Should().Be(333);
        again.Liquidity.Should().BeInAscendingOrder(p => p.Date);
        again.Liquidity[^1].Date.Should().Be(new DateOnly(2026, 12, 1));
    }

    // FR-4: a scan the API stops is stored as cancelled with how far it got, never left running.
    [Fact]
    public async Task Run_ShouldBeStoredAsCancelledWithHowFarItGot_WhenItIsStoppedMidway()
    {
        using var stop = new CancellationTokenSource();
        var stored = await RunUntilAsync(Filter(333_000m), new CancellingMarket(Market(), "INIT", stop), stop.Token);

        // Stopped while it read INIT, the third ticker: two were read, and the next run begins at INIT.
        stored.Status.Should().Be(RunStatus.Cancelled);
        stored.TickersRead.Should().Be(2);
        stored.StopReason.Should().Be("The scan was stopped after 2 of 8 tickers.");
        stored.NextTicker.Should().Be("INIT");
        stored.CompletedAt.Should().Be(Clock.GetUtcNow());
    }

    [Fact]
    public async Task Run_ShouldBeStoredAsCancelled_WhenItIsStoppedBeforeReadingTheUniverse()
    {
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();

        var stored = await RunUntilAsync(Filter(333_001m), Market(), stop.Token);

        stored.Status.Should().Be(RunStatus.Cancelled);
        stored.TickersRead.Should().Be(0);
        stored.StopReason.Should().Be("The scan was stopped before it read any ticker.");
    }

    // Starts a run, scans it with the given token, and reads back what was stored.
    private async Task<ScanRun> RunUntilAsync(ScanFilter filter, IMarketDataProvider market, CancellationToken token)
    {
        long runId;
        await using (var db = database.NewContext())
        {
            runId = (await new ScanService(db, market, Clock, NullLogger<ScanService>.Instance, NoWait)
                .StartAsync(filter, ScanTrigger.OnDemand, CancellationToken.None)).Id;
        }

        await using (var db = database.NewContext())
        {
            await new ScanService(db, market, Clock, NullLogger<ScanService>.Instance, NoWait).RunAsync(runId, token);
        }

        await using var read = database.NewContext();
        return await read.ScanRuns.AsNoTracking().SingleAsync(r => r.Id == runId, CancellationToken.None);
    }

    [Fact]
    public async Task Run_ShouldListAPutWhoseCollateralEqualsTheCash_AndDropItForACentLess()
    {
        var wide = await ScanAsync(Filter(1_000_000m));
        var best = wide.Candidates[0];
        var price = best.UnderlyingPrice;

        var exact = await ScanAsync(Filter(best.Collateral, price, price));
        exact.Candidates.Should().ContainSingle()
            .Which.Should().Match<ScanCandidateView>(c =>
                c.Underlying == best.Underlying && c.Strike == best.Strike && c.Expiry == best.Expiry
                && c.Collateral == best.Collateral);

        var short1 = await ScanAsync(Filter(best.Collateral - 0.01m, price, price));
        short1.Candidates.Should().NotContain(c => c.Strike == best.Strike && c.Expiry == best.Expiry);
        short1.Candidates.Should().OnlyContain(c => c.Collateral <= best.Collateral - 0.01m);
    }

    [Fact]
    public async Task Run_ShouldEndCompleteWithNoCandidates_WhenNoPutFitsTheCash()
    {
        var run = await ScanAsync(Filter(100m));

        run.Status.Should().Be(RunStatus.Complete);
        run.TickersRead.Should().Be(8);
        run.Candidates.Should().BeEmpty();
    }

    // FR-17: a scan that lists nothing still says how fresh the data it read was, so the tab can badge it.
    [Fact]
    public async Task Run_ShouldSayHowFreshTheDataItReadWas_WhenItListsNothing()
    {
        var run = await ScanAsync(Filter(100m));

        run.Candidates.Should().BeEmpty();
        run.Freshness.Should().Be(DataFreshness.Simulated);
        run.QuotedAt.Should().Be(Clock.GetUtcNow());
    }

    // FR-17: the run takes the least live of what it read, at the oldest time read at that freshness.
    [Fact]
    public async Task Run_ShouldTakeTheLeastLiveDataItRead_AtItsOldestTime()
    {
        var older = Clock.GetUtcNow().AddMinutes(-20);
        var newer = Clock.GetUtcNow().AddMinutes(-15);
        var market = new RelabellingMarket(Market(), new Dictionary<string, (Freshness, DateTimeOffset)>
        {
            ["ACME"] = (Freshness.Delayed, older),
            ["STRK"] = (Freshness.Delayed, newer),
        });

        // A cash amount no other test scans with, so no earlier run's resume point moves where this one begins.
        var run = await ScanAsync(Filter(101m), market);

        run.Freshness.Should().Be(DataFreshness.Delayed);
        run.QuotedAt.Should().Be(older);
    }

    // FR-17: a ticker's stock quote counts, and so does its option chain, each on its own.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Run_ShouldCountTheQuoteAndTheChainEachOnItsOwn_WhenOnlyOneIsNotLive(bool quote, bool chain)
    {
        var at = Clock.GetUtcNow().AddMinutes(-15);
        var market = new RelabellingMarket(
            Market(), new Dictionary<string, (Freshness, DateTimeOffset)> { ["GLBX"] = (Freshness.Delayed, at) }, quote, chain);

        // A cash amount no other test scans with, so no earlier run's resume point moves where this one begins.
        var run = await ScanAsync(Filter(quote ? 102m : 103m), market);

        run.Freshness.Should().Be(DataFreshness.Delayed);
        run.QuotedAt.Should().Be(at);
    }

    // FR-17: a run that read nothing has no freshness to show.
    [Fact]
    public async Task Run_ShouldSayNoFreshness_WhenItReadNothing()
    {
        var run = await ScanAsync(Filter(100m), new NoUniverseMarket(Market()));

        run.Freshness.Should().BeNull();
        run.QuotedAt.Should().BeNull();
    }

    // FR-4: a rate limit is retried, then stops the run, which is stored partial with what it found before.
    [Fact]
    public async Task Run_ShouldEndPartialWithItsReasonAndKeepItsCandidates_WhenTheRateLimitOutlastsTheRetries()
    {
        var limited = new RateLimitedMarket(Market(), "STRK");

        // A cash amount no other test scans with, so no earlier run's resume point moves where this one begins.
        var run = await ScanAsync(Filter(999_000m), limited);

        run.Status.Should().Be(RunStatus.Partial);
        run.TickersRead.Should().Be(3);
        run.UniverseSize.Should().Be(8);
        run.StopReason.Should().Be("The provider's rate limit stopped the scan after 3 of 8 tickers.");
        run.Candidates.Select(c => c.Underlying).Should().BeSubsetOf(["ACME", "GLBX", "INIT"]);
        run.Candidates.Should().NotBeEmpty();
        limited.Refusals.Should().Be(ScanOptions.Default.RateLimitRetries + 1);
    }

    // FR-4, D-5: a run a rate limit cut short leaves where it stopped, and the next run with the same filter begins
    // there and wraps round to the top, so the end of the alphabet is read too.
    [Fact]
    public async Task Run_ShouldBeginWhereTheLastRunWithTheSameFilterStopped_AndWrapRoundToTheTop()
    {
        var first = await ScanAsync(Filter(777_000m), new RateLimitedMarket(Market(), "STRK"));
        var recorded = new RecordingMarket(Market());
        var second = await ScanAsync(Filter(777_000m), recorded);

        first.Status.Should().Be(RunStatus.Partial);
        first.StartTicker.Should().BeNull();
        await using (var db = database.NewContext())
        {
            (await db.ScanRuns.AsNoTracking().SingleAsync(r => r.Id == first.Id)).NextTicker.Should().Be("STRK");
            (await db.ScanRuns.AsNoTracking().SingleAsync(r => r.Id == second.Id)).NextTicker.Should().BeNull(
                "a run that went through its whole list leaves no resume point");
        }

        second.Status.Should().Be(RunStatus.Complete);
        second.StartTicker.Should().Be("STRK");
        second.TickersRead.Should().Be(8);
        recorded.Quoted[0].Should().Be("STRK");
        recorded.Quoted.Should().HaveCount(8).And.OnlyHaveUniqueItems();
        recorded.Quoted.Should().ContainInOrder("ACME", "GLBX", "INIT").And.EndWith(["ACME", "GLBX", "INIT"]);
    }

    private async Task<ScanRunView> MergedAsync(long runId)
    {
        await using var read = database.NewContext();
        return (await new ScanService(read, Market(), Clock, NullLogger<ScanService>.Instance).MergedAsync(runId, CancellationToken.None))!;
    }

    // FR-4 (the maintainer's ruling of 2026-12-01): the Scanner shows one list for a pass through the alphabet that
    // a rate limit split over several runs, each ticker from the newest run that read it.
    [Fact]
    public async Task Merged_ShouldListTheRunsItResumedFrom_WhenARateLimitSplitThePassOverSeveralRuns()
    {
        var filter = Filter(888_000m);
        var first = await ScanAsync(filter, new RateLimitedMarket(Market(), "STRK"));
        var second = await ScanAsync(filter, new RateLimitedMarket(Market(), "ACME"));

        var merged = await MergedAsync(second.Id);

        // The first read ACME to INIT and stopped at STRK; the second began at STRK, wrapped and stopped at ACME.
        merged.Id.Should().Be(second.Id);
        merged.Slices.Select(s => (s.RunId, s.StartTicker, s.NextTicker)).Should().Equal(
            (second.Id, "STRK", "ACME"), (first.Id, (string?)null, "STRK"));
        merged.Slices.Select(s => s.TickersRead).Should().Equal(5, 3);
        merged.Candidates.Select(c => c.Underlying).Should().BeEquivalentTo(
            first.Candidates.Select(c => c.Underlying).Concat(second.Candidates.Select(c => c.Underlying)));
        merged.Candidates.Should().OnlyContain(c => c.RunId == (string.CompareOrdinal(c.Underlying, "STRK") < 0 ? first.Id : second.Id));
        merged.Candidates.Select(c => c.ProjectedAnnualizedReturn).Should().BeInDescendingOrder();
    }

    // FR-17 (the maintainer's ruling of 2026-12-01): a merged list is badged by the least live data any of its runs
    // read, share quotes included, at the oldest time read at it.
    [Fact]
    public async Task Merged_ShouldTakeTheLeastLiveDataOfEveryRun_AtItsOldestTime()
    {
        var filter = Filter(888_500m);
        var at = Clock.GetUtcNow().AddMinutes(-25);
        var first = await ScanAsync(filter, new RelabellingMarket(
            new RateLimitedMarket(Market(), "STRK"),
            new Dictionary<string, (Freshness, DateTimeOffset)> { ["ACME"] = (Freshness.Delayed, at) }, quote: true, chain: false));
        var second = await ScanAsync(filter, new RelabellingMarket(
            new RateLimitedMarket(Market(), "ACME"), new Dictionary<string, (Freshness, DateTimeOffset)>()));

        var merged = await MergedAsync(second.Id);

        first.Freshness.Should().Be(DataFreshness.Delayed);
        second.Freshness.Should().Be(DataFreshness.Live);
        merged.Slices.Should().HaveCount(2);
        merged.Freshness.Should().Be(DataFreshness.Delayed);
        merged.QuotedAt.Should().Be(at);
    }

    [Fact]
    public async Task Merged_ShouldTakeTheLeastLiveData_WhenItIsInTheNewerRun()
    {
        // The list reads the newer run first, so the delayed data has to outlast the live run read after it.
        var filter = Filter(888_550m);
        var at = Clock.GetUtcNow().AddMinutes(-25);
        var first = await ScanAsync(filter, new RelabellingMarket(
            new RateLimitedMarket(Market(), "STRK"), new Dictionary<string, (Freshness, DateTimeOffset)>()));
        var second = await ScanAsync(filter, new RelabellingMarket(
            new RateLimitedMarket(Market(), "ACME"),
            new Dictionary<string, (Freshness, DateTimeOffset)> { ["STRK"] = (Freshness.Delayed, at) }, quote: true, chain: false));

        var merged = await MergedAsync(second.Id);

        first.Freshness.Should().Be(DataFreshness.Live);
        second.Freshness.Should().Be(DataFreshness.Delayed);
        merged.Slices.Should().HaveCount(2);
        merged.Freshness.Should().Be(DataFreshness.Delayed);
        merged.QuotedAt.Should().Be(at);
    }

    [Fact]
    public async Task Merged_ShouldStillListTheRunItResumedFrom_WhenTheTickerItStoppedAtHasLeftTheList()
    {
        var filter = Filter(888_050m);
        // The first read ACME to INIT and stopped at STRK; STRK then left the optionable list, so the second began at
        // TYRL, wrapped and stopped at ACME.
        var first = await ScanAsync(filter, new RateLimitedMarket(Market(), "STRK"));
        var second = await ScanAsync(filter, new RateLimitedMarket(new ShortListMarket(Market(), "STRK"), "ACME"));

        var merged = await MergedAsync(second.Id);

        merged.Slices.Select(s => (s.RunId, s.StartTicker, s.NextTicker)).Should().Equal(
            (second.Id, "STRK", "ACME"), (first.Id, (string?)null, "STRK"));
        merged.Candidates.Should().Contain(c => c.RunId == first.Id && c.Underlying == "GLBX");
        merged.Candidates.Should().NotContain(c => c.Underlying == "STRK");
    }

    [Fact]
    public async Task Merged_ShouldShowTheRunAlone_WhenItWentThroughItsWholeList()
    {
        var filter = Filter(888_100m);
        await ScanAsync(filter, new RateLimitedMarket(Market(), "STRK"));
        var second = await ScanAsync(filter);

        var merged = await MergedAsync(second.Id);

        merged.Slices.Should().ContainSingle().Which.RunId.Should().Be(second.Id);
        merged.Candidates.Should().OnlyContain(c => c.RunId == second.Id);
    }

    [Fact]
    public async Task Merged_ShouldLeaveOutAnEarlierRunsTicker_WhenANewerRunReadItAgainAndDidNotListIt()
    {
        var filter = Filter(888_200m);
        // ACME to INIT, stopped at STRK; then STRK round to GLBX, stopped at INIT: GLBX read twice, and the second
        // time it had no puts to list.
        var first = await ScanAsync(filter, new RateLimitedMarket(Market(), "STRK"));
        var second = await ScanAsync(filter, new RateLimitedMarket(new NoPutsMarket(Market(), "GLBX"), "INIT"));

        var merged = await MergedAsync(second.Id);

        first.Candidates.Should().Contain(c => c.Underlying == "GLBX", "the first run listed it");
        merged.Slices.Should().HaveCount(2);
        merged.Candidates.Should().NotContain(c => c.Underlying == "GLBX", "the newer run read it and did not list it");
        merged.Candidates.Should().Contain(c => c.Underlying == "ACME" && c.RunId == second.Id);
    }

    [Fact]
    public async Task Merged_ShouldStopGoingBack_WhenTheRunsAddedHaveComeRoundToWhereTheNewestStopped()
    {
        var filter = Filter(888_400m);
        // ACME to INIT, stopped at STRK; STRK round to ACME, stopped at GLBX; GLBX to STRK, stopped at TYRL.
        var first = await ScanAsync(filter, new RateLimitedMarket(Market(), "STRK"));
        var second = await ScanAsync(filter, new RateLimitedMarket(Market(), "GLBX"));
        var third = await ScanAsync(filter, new RateLimitedMarket(Market(), "TYRL"));

        var merged = await MergedAsync(third.Id);

        merged.Slices.Select(s => s.RunId).Should().Equal([third.Id, second.Id], "the second already covers the first's stretch");
        merged.Candidates.Should().NotContain(c => c.RunId == first.Id);
    }

    [Fact]
    public async Task Merged_ShouldShowTheRunAlone_WhenTheRunBeforeItUsedAnotherFilter()
    {
        await ScanAsync(Filter(888_300m), new RateLimitedMarket(Market(), "STRK"));
        var other = await ScanAsync(Filter(888_301m), new RateLimitedMarket(Market(), "STRK"));

        var merged = await MergedAsync(other.Id);

        merged.Slices.Should().ContainSingle().Which.StartTicker.Should().BeNull();
    }

    // FR-4 (the maintainer's ruling of 2026-12-01): the latest run, which GET /api/scanner/runs/latest serves, is the
    // merged list, not the newest run alone.
    [Fact]
    public async Task Latest_ShouldBeTheMergedList_WhenTheNewestRunResumedFromAnother()
    {
        var filter = Filter(888_500m);
        var first = await ScanAsync(filter, new RateLimitedMarket(Market(), "STRK"));
        var second = await ScanAsync(filter, new RateLimitedMarket(Market(), "ACME"));

        await using var read = database.NewContext();
        var latest = (await new ScanService(read, Market(), Clock, NullLogger<ScanService>.Instance).LatestAsync(CancellationToken.None))!;

        latest.Id.Should().Be(second.Id);
        latest.Slices.Select(s => s.RunId).Should().Equal(second.Id, first.Id);
        latest.Candidates.Should().Contain(c => c.RunId == first.Id).And.Contain(c => c.RunId == second.Id);
    }

    private async Task<long> StartOnlyAsync(ScanFilter filter)
    {
        await using var db = database.NewContext();
        return (await new ScanService(db, Market(), Clock, NullLogger<ScanService>.Instance, NoWait)
            .StartAsync(filter, ScanTrigger.OnDemand, CancellationToken.None)).Id;
    }

    private async Task RunOnlyAsync(long runId, IMarketDataProvider market)
    {
        await using var db = database.NewContext();
        await new ScanService(db, market, Clock, NullLogger<ScanService>.Instance, NoWait).RunAsync(runId, CancellationToken.None);
    }

    // Two runs can overlap: an on-demand scan started while the scheduled one is still running. The run stored just
    // before the newest one then did not lead into it, so the merge leaves it out unless it stopped where the newest
    // began with the same filter.
    [Fact]
    public async Task Merged_ShouldShowTheRunAlone_WhenTheRunBeforeItStoppedSomewhereElse()
    {
        var filter = Filter(888_600m);
        await ScanAsync(filter, new RateLimitedMarket(Market(), "STRK"));
        var overlapping = await StartOnlyAsync(filter);
        var newest = await StartOnlyAsync(filter);

        // The newest runs first, so it resumes from the first at STRK and stops at ACME; the overlapping run then also
        // resumes at STRK but stops at TYRL.
        await RunOnlyAsync(newest, new RateLimitedMarket(Market(), "ACME"));
        await RunOnlyAsync(overlapping, new RateLimitedMarket(Market(), "TYRL"));

        var merged = await MergedAsync(newest);

        merged.Slices.Should().ContainSingle().Which.StartTicker.Should().Be("STRK");
        merged.Candidates.Should().OnlyContain(c => c.RunId == newest);
    }

    [Fact]
    public async Task Merged_ShouldShowTheRunAlone_WhenTheRunBeforeItStoppedWhereItBeganWithAnotherFilter()
    {
        var filter = Filter(888_700m);
        await ScanAsync(filter, new RateLimitedMarket(Market(), "STRK"));
        var overlapping = await StartOnlyAsync(Filter(888_701m));
        var newest = await StartOnlyAsync(filter);

        // The newest resumes from the first at STRK and stops at ACME; the overlapping run, on another filter, begins
        // at the top and stops at STRK, just where the newest began.
        await RunOnlyAsync(newest, new RateLimitedMarket(Market(), "ACME"));
        await RunOnlyAsync(overlapping, new RateLimitedMarket(Market(), "STRK"));

        var merged = await MergedAsync(newest);

        merged.Slices.Should().ContainSingle().Which.StartTicker.Should().Be("STRK");
        merged.Candidates.Should().OnlyContain(c => c.RunId == newest);
    }

    [Fact]
    public async Task Run_ShouldBeginAtTheTop_WhenTheRunCutShortUsedAnotherFilter()
    {
        await ScanAsync(Filter(555_000m), new RateLimitedMarket(Market(), "STRK"));
        var recorded = new RecordingMarket(Market());

        var run = await ScanAsync(Filter(555_001m), recorded);

        run.StartTicker.Should().BeNull();
        recorded.Quoted.Should().HaveCount(8).And.BeInAscendingOrder(StringComparer.Ordinal);
    }

    // FR-4: a run the API stopped mid-way leaves where it was, and the next run with its filter begins there.
    [Fact]
    public async Task Run_ShouldBeginWhereAnInterruptedRunStopped_WhenTheApiStartsAgain()
    {
        long interrupted;
        await using (var db = database.NewContext())
        {
            var service = new ScanService(db, Market(), Clock, NullLogger<ScanService>.Instance);
            interrupted = (await service.StartAsync(Filter(666_000m), ScanTrigger.Scheduled, CancellationToken.None)).Id;
            var run = await db.ScanRuns.SingleAsync(r => r.Id == interrupted);
            run.UniverseSize = 8;
            run.TickersRead = 2;
            run.NextTicker = "INIT";
            await db.SaveChangesAsync();
            await service.FailInterruptedAsync(CancellationToken.None);
        }

        var next = await ScanAsync(Filter(666_000m));

        next.StartTicker.Should().Be("INIT");
        next.Status.Should().Be(RunStatus.Complete);
    }

    [Fact]
    public async Task Run_ShouldSkipTheTickerAndEndPartial_WhenTheProviderWillNotServeOne()
    {
        var market = new RefusingMarket(Market(), "INIT", MarketDataErrorKind.NotEntitled);

        var run = await ScanAsync(Filter(1_000_000m), market);

        run.Status.Should().Be(RunStatus.Partial);
        run.TickersRead.Should().Be(7);
        run.StopReason.Should().Be("The provider would not serve 1 of 8 tickers.");
        run.Candidates.Should().NotContain(c => c.Underlying == "INIT");
    }

    // A ticker the provider will not serve is passed over, so a rate limit on the next one leaves the resume point
    // there, and the next run does not read the refused ticker first.
    [Fact]
    public async Task Run_ShouldMoveTheResumePointPastASkippedTicker_WhenTheRateLimitStopsTheRunOnTheNextOne()
    {
        var market = new RefusingMarket(new RateLimitedMarket(Market(), "STRK"), "INIT", MarketDataErrorKind.NotEntitled);

        var run = await ScanAsync(Filter(333_000m), market);

        run.Status.Should().Be(RunStatus.Partial);
        run.TickersRead.Should().Be(2);
        await using var db = database.NewContext();
        (await db.ScanRuns.AsNoTracking().SingleAsync(r => r.Id == run.Id)).NextTicker.Should().Be("STRK");
    }

    [Fact]
    public async Task Run_ShouldFail_WhenTheUniverseCannotBeRead()
    {
        var run = await ScanAsync(Filter(1_000_000m), new NoUniverseMarket(Market()));

        run.Status.Should().Be(RunStatus.Failed);
        run.UniverseSize.Should().Be(0);
        run.StopReason.Should().Be("The provider could not be reached before the list of optionable tickers was read.");
    }

    [Fact]
    public async Task FailInterrupted_ShouldEndARunLeftRunning_WhenTheApiStarts()
    {
        long runId;
        await using (var db = database.NewContext())
        {
            var service = new ScanService(db, Market(), Clock, NullLogger<ScanService>.Instance);
            var run = await service.StartAsync(Filter(5_000m), ScanTrigger.Scheduled, CancellationToken.None);
            runId = run.Id;
        }

        await using (var db = database.NewContext())
        {
            (await new ScanService(db, Market(), Clock, NullLogger<ScanService>.Instance)
                .FailInterruptedAsync(CancellationToken.None)).Should().BeGreaterThanOrEqualTo(1);
        }

        await using var read = database.NewContext();
        var stored = await read.ScanRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
        stored.Status.Should().Be(RunStatus.Failed);
        stored.StopReason.Should().Be("The API stopped during the scan, after 0 of 0 tickers.");
        stored.CompletedAt.Should().Be(Clock.GetUtcNow());
    }

    [Fact]
    public async Task FailInterrupted_ShouldKeepARunPartialWithItsCandidates_WhenItHadReadATicker()
    {
        long runId;
        await using (var db = database.NewContext())
        {
            var service = new ScanService(db, Market(), Clock, NullLogger<ScanService>.Instance);
            runId = (await service.StartAsync(Filter(5_000m), ScanTrigger.Scheduled, CancellationToken.None)).Id;
        }

        // The API stopped three tickers into a ten-ticker run, after storing one candidate.
        await using (var db = database.NewContext())
        {
            var run = await db.ScanRuns.SingleAsync(r => r.Id == runId);
            run.UniverseSize = 10;
            run.TickersRead = 3;
            run.Candidates.Add(new ScanCandidate { Underlying = "SYNA", UnderlyingPrice = 40m, Strike = 38m, Collateral = 3800m });
            await db.SaveChangesAsync();
        }

        await using (var db = database.NewContext())
        {
            (await new ScanService(db, Market(), Clock, NullLogger<ScanService>.Instance)
                .FailInterruptedAsync(CancellationToken.None)).Should().BeGreaterThanOrEqualTo(1);
        }

        await using var read = database.NewContext();
        var stored = await read.ScanRuns.AsNoTracking().Include(r => r.Candidates).SingleAsync(r => r.Id == runId);
        stored.Status.Should().Be(RunStatus.Partial);
        stored.StopReason.Should().Be("The API stopped during the scan, after 3 of 10 tickers.");
        stored.CompletedAt.Should().Be(Clock.GetUtcNow());
        stored.Candidates.Should().ContainSingle().Which.Underlying.Should().Be("SYNA");
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Forwards every call, except that one ticker's quote fails with <paramref name="kind"/>.</summary>
    private class RefusingMarket(IMarketDataProvider inner, string ticker, MarketDataErrorKind kind) : IMarketDataProvider
    {
        public int Refusals { get; private set; }

        protected IMarketDataProvider Inner => inner;

        public Task<IReadOnlyList<OptionableAsset>> GetOptionableAssetsAsync(CancellationToken cancellationToken) =>
            inner.GetOptionableAssetsAsync(cancellationToken);

        public Task<StockQuote> GetLatestStockQuoteAsync(Ticker ticker1, CancellationToken cancellationToken)
        {
            if (ticker1.Value != ticker)
            {
                return inner.GetLatestStockQuoteAsync(ticker1, cancellationToken);
            }

            Refusals++;
            throw new MarketDataException(kind, "Synthetic refusal.", kind == MarketDataErrorKind.RateLimited ? TimeSpan.Zero : null);
        }

        public Task<IReadOnlyList<DailyBar>> GetDailyBarsAsync(Ticker ticker1, DateOnly firstDate, DateOnly lastDate,
            CancellationToken cancellationToken) => inner.GetDailyBarsAsync(ticker1, firstDate, lastDate, cancellationToken);

        public Task<IReadOnlyList<OptionChainEntry>> GetOptionChainAsync(Ticker underlying, DateOnly expiry,
            CancellationToken cancellationToken) => inner.GetOptionChainAsync(underlying, expiry, cancellationToken);

        public Task<IReadOnlyList<OptionContract>> GetOptionContractsAsync(Ticker underlying, DateOnly firstExpiry,
            DateOnly lastExpiry, CancellationToken cancellationToken) =>
            inner.GetOptionContractsAsync(underlying, firstExpiry, lastExpiry, cancellationToken);

        public Task<IReadOnlyList<OptionBar>> GetOptionBarsAsync(OptionSymbol contract, DateOnly firstDate,
            DateOnly lastDate, CancellationToken cancellationToken) =>
            inner.GetOptionBarsAsync(contract, firstDate, lastDate, cancellationToken);

        public Task<IReadOnlyList<MarketSession>> GetMarketCalendarAsync(DateOnly firstDate, DateOnly lastDate,
            CancellationToken cancellationToken) => inner.GetMarketCalendarAsync(firstDate, lastDate, cancellationToken);

        public Task<CorporateActions> GetCorporateActionsAsync(Ticker ticker1, DateOnly firstDate, DateOnly lastDate,
            CancellationToken cancellationToken) => inner.GetCorporateActionsAsync(ticker1, firstDate, lastDate, cancellationToken);
    }

    private sealed class RateLimitedMarket(IMarketDataProvider inner, string ticker)
        : RefusingMarket(inner, ticker, MarketDataErrorKind.RateLimited);

    /// <summary>Forwards every call, but leaves one ticker off the list of optionable tickers.</summary>
    private sealed class ShortListMarket(IMarketDataProvider market, string leftOff)
        : RefusingMarket(market, "NONE", MarketDataErrorKind.Unavailable), IMarketDataProvider
    {
        async Task<IReadOnlyList<OptionableAsset>> IMarketDataProvider.GetOptionableAssetsAsync(CancellationToken cancellationToken) =>
            [.. (await Inner.GetOptionableAssetsAsync(cancellationToken)).Where(a => a.Ticker.Value != leftOff)];
    }

    /// <summary>Forwards every call, but lists no options for one ticker.</summary>
    private sealed class NoPutsMarket(IMarketDataProvider market, string ticker)
        : RefusingMarket(market, "NONE", MarketDataErrorKind.Unavailable), IMarketDataProvider
    {
        async Task<IReadOnlyList<OptionChainEntry>> IMarketDataProvider.GetOptionChainAsync(Ticker underlying, DateOnly expiry,
            CancellationToken cancellationToken) =>
            underlying.Value == ticker ? [] : await Inner.GetOptionChainAsync(underlying, expiry, cancellationToken);
    }

    /// <summary>Forwards every call and records the order the stock quotes were asked for in.</summary>
    private sealed class RecordingMarket(IMarketDataProvider market)
        : RefusingMarket(market, "NONE", MarketDataErrorKind.Unavailable), IMarketDataProvider
    {
        public List<string> Quoted { get; } = [];

        Task<StockQuote> IMarketDataProvider.GetLatestStockQuoteAsync(Ticker ticker, CancellationToken cancellationToken)
        {
            Quoted.Add(ticker.Value);
            return Inner.GetLatestStockQuoteAsync(ticker, cancellationToken);
        }
    }

    /// <summary>Forwards every call, and stops the scan as one ticker's quote comes back.</summary>
    private sealed class CancellingMarket(IMarketDataProvider market, string ticker, CancellationTokenSource stop)
        : RefusingMarket(market, "NONE", MarketDataErrorKind.Unavailable), IMarketDataProvider
    {
        async Task<StockQuote> IMarketDataProvider.GetLatestStockQuoteAsync(Ticker asked, CancellationToken cancellationToken)
        {
            var quote = await Inner.GetLatestStockQuoteAsync(asked, cancellationToken);
            if (asked.Value == ticker)
            {
                await stop.CancelAsync();
            }

            return quote;
        }
    }

    /// <summary>
    /// Forwards every call, but marks every quote live except the tickers named, whose stock quote and option chain
    /// (each when asked) carry the freshness and time given.
    /// </summary>
    private sealed class RelabellingMarket(
        IMarketDataProvider market, IReadOnlyDictionary<string, (Freshness Freshness, DateTimeOffset AsOf)> marked,
        bool quote = true, bool chain = true)
        : RefusingMarket(market, "NONE", MarketDataErrorKind.Unavailable), IMarketDataProvider
    {
        private Provenance For(string ticker, Provenance seen, bool mark) => mark && marked.TryGetValue(ticker, out var m)
            ? new Provenance(seen.Source, m.Freshness, m.AsOf)
            : new Provenance(seen.Source, Freshness.Live, seen.AsOf);

        async Task<StockQuote> IMarketDataProvider.GetLatestStockQuoteAsync(Ticker ticker, CancellationToken cancellationToken)
        {
            var read = await Inner.GetLatestStockQuoteAsync(ticker, cancellationToken);
            return read with { Provenance = For(ticker.Value, read.Provenance, quote) };
        }

        async Task<IReadOnlyList<OptionChainEntry>> IMarketDataProvider.GetOptionChainAsync(Ticker underlying, DateOnly expiry,
            CancellationToken cancellationToken) =>
            [.. (await Inner.GetOptionChainAsync(underlying, expiry, cancellationToken))
                .Select(o => o with { Provenance = For(underlying.Value, o.Provenance, chain) })];
    }

    private sealed class NoUniverseMarket(IMarketDataProvider inner)
        : RefusingMarket(inner, "NONE", MarketDataErrorKind.Unavailable), IMarketDataProvider
    {
        Task<IReadOnlyList<OptionableAsset>> IMarketDataProvider.GetOptionableAssetsAsync(CancellationToken cancellationToken) =>
            throw new MarketDataException(MarketDataErrorKind.Unavailable, "Synthetic outage.");
    }
}
