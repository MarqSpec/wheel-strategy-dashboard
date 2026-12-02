using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.History;
using MarqSpec.WheelStrategyDashboard.Core.Rules;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.History;

// reference: REQUIREMENTS.md FR-12, FR-20;
// Each measure on synthetic puts and cycles whose answer is counted by hand.
public class AccuracyMeasuresTests
{
    private static FollowedPut Put(decimal? delta) =>
        new("GLBX", 50m, new DateOnly(2026, 4, 6), new DateOnly(2026, 3, 2), delta, 2.00m, new Cutoffs(), [], DataFreshness.Simulated);

    private static readonly CutoffKind[] Every = Enum.GetValues<CutoffKind>();

    private static PutFollowUpResult Ended(PutOutcome held, CutoffKind? first = null, params CutoffFiring[] firings) =>
        new(held, first is null ? held : PutOutcome.CutoffFirst, first, firings, Every);

    private static PutFollowUpResult Measured(CutoffKind[] measured, params CutoffFiring[] firings) =>
        new(PutOutcome.ExpiredWorthless, PutOutcome.ExpiredWorthless, null, firings, measured);

    private static CutoffFiring Fired(CutoffKind kind, decimal? change) => new(kind, new DateOnly(2026, 3, 16), change);

    private static LinkedCycleResult Cycle(long id, DateTimeOffset closedAt) =>
        new(id, "GLBX", closedAt.AddDays(-30), closedAt, id + 100, closedAt.AddDays(-31), 0.20m, 1.00m, 5000m, 36, 0.18m, 150m, 5000m, 30);

    [Theory]
    [InlineData(0, true)]
    [InlineData(19, true)]
    [InlineData(20, false)]
    public void IsThin_ShouldFlagASampleUnderTwenty(int size, bool thin) =>
        AccuracyMeasures.IsThin(size).Should().Be(thin);

    [Fact]
    public void ProjectedVsRealized_ShouldListLatestClosedFirstWithItsSampleSize()
    {
        var march = new DateTimeOffset(2026, 3, 31, 20, 0, 0, TimeSpan.Zero);
        var view = AccuracyMeasures.ProjectedVsRealized([Cycle(1, march), Cycle(2, march.AddDays(14)), Cycle(3, march.AddDays(-14))]);

        view.SampleSize.Should().Be(3);
        view.Thin.Should().BeTrue();
        view.Cycles.Select(c => c.CycleId).Should().Equal(2, 1, 3);
    }

    [Fact]
    public void ProjectedVsRealized_ShouldNotBeThin_WhenTwentyCyclesClosed()
    {
        var start = new DateTimeOffset(2026, 1, 5, 20, 0, 0, TimeSpan.Zero);
        var view = AccuracyMeasures.ProjectedVsRealized(Enumerable.Range(1, 20).Select(i => Cycle(i, start.AddDays(i))));

        view.Thin.Should().BeFalse();
    }

    [Fact]
    public void AssignmentCalibration_ShouldBucketByAbsoluteDeltaAtEntry_WithTheRateOfEach()
    {
        var view = AccuracyMeasures.AssignmentCalibration(
        [
            (Put(-0.17m), Ended(PutOutcome.ExpiredWorthless)),
            (Put(-0.18m), Ended(PutOutcome.Assigned)),
            (Put(-0.20m), Ended(PutOutcome.Assigned)),
            (Put(-0.22m), Ended(PutOutcome.ExpiredWorthless)),
            (Put(-0.24m), Ended(PutOutcome.ExpiredWorthless, CutoffKind.ProfitTake)),
            (Put(-0.27m), Ended(PutOutcome.Assigned, CutoffKind.StrikeTested)),
            (Put(null), Ended(PutOutcome.Assigned)),
            (Put(-0.21m), Ended(PutOutcome.Unknown)),
        ]);

        view.SampleSize.Should().Be(6);
        view.Thin.Should().BeTrue();
        view.WithoutDelta.Should().Be(1);
        view.Buckets.Should().Equal(
            new DeltaBucketView(0.15m, 0.20m, 1, 2, 0.5m, true),
            new DeltaBucketView(0.20m, 0.25m, 1, 3, 1m / 3m, true),
            new DeltaBucketView(0.25m, 0.30m, 1, 1, 1m, true));
    }

    [Fact]
    public void AssignmentCalibration_ShouldHoldNoBucket_WhenNoPutReachedAKnownExpiry()
    {
        var view = AccuracyMeasures.AssignmentCalibration([(Put(-0.2m), Ended(PutOutcome.Unknown))]);

        view.Should().BeEquivalentTo(new AssignmentCalibrationView(0, true, 0, []));
    }

    [Fact]
    public void Picks_ShouldCountEachEndAndWhatIsNotYetFollowed()
    {
        var view = AccuracyMeasures.Picks(candidates: 40, puts: 7,
        [
            Ended(PutOutcome.ExpiredWorthless),
            Ended(PutOutcome.ExpiredWorthless),
            Ended(PutOutcome.Assigned),
            Ended(PutOutcome.ExpiredWorthless, CutoffKind.ProfitTake),
            Ended(PutOutcome.Unknown),
        ]);

        view.Candidates.Should().Be(40);
        view.Puts.Should().Be(7);
        view.NotYetFollowed.Should().Be(2);
        view.Unknown.Should().Be(1);
        view.SampleSize.Should().Be(4);
        view.Thin.Should().BeTrue();
        view.Outcomes.Should().Equal(
            new OutcomeCountView(PutOutcome.ExpiredWorthless, 2, 0.5m),
            new OutcomeCountView(PutOutcome.Assigned, 1, 0.25m),
            new OutcomeCountView(PutOutcome.CutoffFirst, 1, 0.25m));
        view.FirstCutoffs.Should().Equal(new FirstCutoffCountView(CutoffKind.ProfitTake, 1));
    }

    [Fact]
    public void Picks_ShouldShowZeroShares_WhenNothingHasBeenFollowed()
    {
        var view = AccuracyMeasures.Picks(candidates: 0, puts: 0, []);

        view.SampleSize.Should().Be(0);
        view.Outcomes.Should().OnlyContain(o => o.Count == 0 && o.Share == 0m);
    }

    [Fact]
    public void CutoffHitRate_ShouldCountEachCutoffOverEveryFollowedPutWithTheMedianChangeAfter()
    {
        var view = AccuracyMeasures.CutoffHitRate(
        [
            Ended(PutOutcome.ExpiredWorthless, CutoffKind.ProfitTake,
                Fired(CutoffKind.ProfitTake, 0.03m), Fired(CutoffKind.RollAtDaysToExpiry, 0.01m)),
            Ended(PutOutcome.ExpiredWorthless, CutoffKind.ProfitTake,
                Fired(CutoffKind.ProfitTake, -0.01m), Fired(CutoffKind.RollAtDaysToExpiry, null)),
            Ended(PutOutcome.Assigned, CutoffKind.StrikeTested,
                Fired(CutoffKind.StrikeTested, -0.05m), Fired(CutoffKind.RollAtDaysToExpiry, -0.02m)),
            Ended(PutOutcome.ExpiredWorthless, null, Fired(CutoffKind.RollAtDaysToExpiry, 0.00m)),
        ], followingDays: 10);

        view.SampleSize.Should().Be(4);
        view.FollowingDays.Should().Be(10);
        view.Cutoffs.Should().Equal(
            new CutoffRateView(CutoffKind.ProfitTake, 2, 4, 0.5m, true, 0.01m, 2, true),
            new CutoffRateView(CutoffKind.RollAtDaysToExpiry, 4, 4, 1m, true, 0.00m, 3, true),
            new CutoffRateView(CutoffKind.StrikeTested, 1, 4, 0.25m, true, -0.05m, 1, true),
            new CutoffRateView(CutoffKind.StopLoss, 0, 4, 0m, true, null, 0, true));
    }

    [Fact]
    public void CutoffHitRate_ShouldCountEachCutoffOnlyOverThePutsItWasMeasuredOn()
    {
        CutoffKind[] noOptionCloses = [CutoffKind.RollAtDaysToExpiry, CutoffKind.StrikeTested];
        var view = AccuracyMeasures.CutoffHitRate(
        [
            Measured(Every, Fired(CutoffKind.ProfitTake, 0.02m), Fired(CutoffKind.RollAtDaysToExpiry, 0.01m)),
            Measured(Every, Fired(CutoffKind.RollAtDaysToExpiry, 0.01m)),
            Measured(noOptionCloses, Fired(CutoffKind.RollAtDaysToExpiry, 0.01m)),
            Measured(noOptionCloses, Fired(CutoffKind.RollAtDaysToExpiry, 0.01m), Fired(CutoffKind.StrikeTested, -0.04m)),
            Measured([]),
        ], followingDays: 10);

        view.SampleSize.Should().Be(4);
        view.Cutoffs.Select(c => (c.Kind, c.Fired, c.SampleSize, c.Rate)).Should().Equal(
            (CutoffKind.ProfitTake, 1, 2, 0.5m),
            (CutoffKind.RollAtDaysToExpiry, 4, 4, 1m),
            (CutoffKind.StrikeTested, 1, 4, 0.25m),
            (CutoffKind.StopLoss, 0, 2, 0m));
    }

    // A put whose path stops before expiry is measured on nothing, so what fired on it enters no rate and no median.
    [Fact]
    public void CutoffHitRate_ShouldLeaveOutTheFiringsOfAPutMeasuredOnNothing()
    {
        var view = AccuracyMeasures.CutoffHitRate(
        [
            Measured(Every, Fired(CutoffKind.ProfitTake, 0.02m)),
            Measured(Every),
            new PutFollowUpResult(PutOutcome.Unknown, PutOutcome.CutoffFirst, CutoffKind.ProfitTake,
                [Fired(CutoffKind.ProfitTake, 0.50m)], []),
        ], followingDays: 10);

        view.SampleSize.Should().Be(2);
        view.Cutoffs[0].Should().Be(new CutoffRateView(CutoffKind.ProfitTake, 1, 2, 0.5m, true, 0.02m, 1, true));
    }

    // FR-20: the median's own sample is flagged by its own count, apart from the rate's.
    [Fact]
    public void CutoffHitRate_ShouldFlagTheMedianThin_ByTheNumberOfChangesBehindIt()
    {
        // 21 puts: the roll fired on each with its change known; the profit-take fired on each, 19 with a change.
        var followed = Enumerable.Range(0, 21).Select(i => Measured(
            Every,
            Fired(CutoffKind.ProfitTake, i < 19 ? 0.01m : null),
            Fired(CutoffKind.RollAtDaysToExpiry, 0.01m))).ToList();

        var view = AccuracyMeasures.CutoffHitRate(followed, followingDays: 10);

        view.Cutoffs.Select(c => (c.Kind, c.Thin, c.PriceChangeSampleSize, c.PriceChangeThin)).Should().Equal(
            (CutoffKind.ProfitTake, false, 19, true),
            (CutoffKind.RollAtDaysToExpiry, false, 21, false),
            (CutoffKind.StrikeTested, false, 0, true),
            (CutoffKind.StopLoss, false, 0, true));
    }

    [Fact]
    public void CutoffHitRate_ShouldLeaveEachRateNull_WhenNoPutWasFollowed()
    {
        var view = AccuracyMeasures.CutoffHitRate([], followingDays: 10);

        view.SampleSize.Should().Be(0);
        view.Cutoffs.Should().OnlyContain(c => c.Rate == null && c.Fired == 0 && c.SampleSize == 0 && c.Thin);
    }

    [Theory]
    [InlineData(new[] { 0.3, -0.1, 0.2 }, 0.2)]
    [InlineData(new[] { 0.4, 0.1, -0.2, 0.3 }, 0.2)]
    public void Median_ShouldTakeTheMiddleOrTheMeanOfTheMiddleTwo(double[] values, double median) =>
        AccuracyMeasures.Median([.. values.Select(v => (decimal)v)]).Should().Be((decimal)median);

    [Fact]
    public void Median_ShouldBeNull_WhenThereIsNoValue() =>
        AccuracyMeasures.Median([]).Should().BeNull();
}
