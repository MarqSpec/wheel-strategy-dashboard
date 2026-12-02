using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.History;
using MarqSpec.WheelStrategyDashboard.Core.Rules;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.History;

// reference: REQUIREMENTS.md FR-12;
// One synthetic put, GLBX 50 strike sold for 2.00 on Monday 2026-03-02 and expiring Monday 2026-04-06 (35 DTE), under
// the default cutoffs: the profit-take at a 1.00 buy-back, the roll at 21 DTE (2026-03-16), strike tested at a close of
// 50 or below, the stop above a 6.00 buy-back. Each test draws a path whose answer is known.
public class PutFollowUpTests
{
    private static readonly DateOnly Entered = new(2026, 3, 2);
    private static readonly DateOnly Expiry = new(2026, 4, 6);

    private static FollowedPut Put(IReadOnlyList<PathDay> days, Cutoffs? cutoffs = null) =>
        new("GLBX", 50m, Expiry, Entered, -0.25m, 2.00m, cutoffs ?? new Cutoffs(), days, DataFreshness.Simulated);

    // Every weekday from the entry date to 2026-04-24, the underlying at `close` and the put decaying from 1.90 by 0.02 a day.
    private static List<PathDay> Path(Func<DateOnly, decimal>? close = null, Func<DateOnly, int, decimal?>? option = null)
    {
        var days = new List<PathDay>();
        var i = 0;
        for (var date = Entered; date <= new DateOnly(2026, 4, 24); date = date.AddDays(1))
        {
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                continue;
            }

            var optionClose = date <= Expiry ? Math.Max(1.90m - (0.02m * i), 1.10m) : (decimal?)null;
            days.Add(new PathDay(date, close?.Invoke(date) ?? 55m, option is null ? optionClose : option(date, i)));
            i++;
        }

        return days;
    }

    [Fact]
    public void Of_ShouldBeExpiredWorthlessWithOnlyTheRoll_WhenThePriceNeverReachesALevel()
    {
        var result = PutFollowUp.Of(Put(Path()), followingDays: 10);

        result.HeldToExpiry.Should().Be(PutOutcome.ExpiredWorthless);
        result.Outcome.Should().Be(PutOutcome.ExpiredWorthless);
        result.FirstCutoff.Should().BeNull();
        result.Firings.Should().ContainSingle()
            .Which.Should().Be(new CutoffFiring(CutoffKind.RollAtDaysToExpiry, new DateOnly(2026, 3, 16), 0m));
    }

    [Fact]
    public void Of_ShouldBeAssigned_WhenTheCloseAtExpiryIsBelowTheStrikeAndStrikeTestedIsOff()
    {
        var days = Path(close: date => date >= new DateOnly(2026, 3, 30) ? 48m : 55m, option: (_, _) => 3.00m);

        var result = PutFollowUp.Of(Put(days, new Cutoffs { RollWhenStrikeTested = false }), followingDays: 10);

        result.HeldToExpiry.Should().Be(PutOutcome.Assigned);
        result.Outcome.Should().Be(PutOutcome.Assigned);
        result.Firings.Select(f => f.Kind).Should().Equal(CutoffKind.RollAtDaysToExpiry);
    }

    [Fact]
    public void Of_ShouldBeExpiredWorthless_WhenTheCloseAtExpiryEqualsTheStrike()
    {
        var days = Path(close: date => date == Expiry ? 50m : 55m);

        var result = PutFollowUp.Of(Put(days), followingDays: 10);

        result.HeldToExpiry.Should().Be(PutOutcome.ExpiredWorthless);
    }

    [Fact]
    public void Of_ShouldBeAssignedWithNoCutoffFirst_WhenTheStrikeIsOnlyCrossedOnExpiryDay()
    {
        var days = Path(close: date => date == Expiry ? 49m : 55m);

        var result = PutFollowUp.Of(Put(days), followingDays: 10);

        result.Outcome.Should().Be(PutOutcome.Assigned);
        result.Firings.Select(f => f.Kind).Should().NotContain(CutoffKind.StrikeTested);
    }

    [Fact]
    public void Of_ShouldPutTheProfitTakeFirstAndMeasureThePriceAfter_WhenTheBuyBackFallsToTheLevel()
    {
        // The put closes at 1.00 on Friday 2026-03-06, the fifth day; the underlying is 55 then and 56.10 three trading days later.
        var days = Path(
            close: date => date >= new DateOnly(2026, 3, 11) ? 56.10m : 55m,
            option: (date, _) => date >= new DateOnly(2026, 3, 6) ? 1.00m : 1.50m);

        var result = PutFollowUp.Of(Put(days), followingDays: 3);

        result.Outcome.Should().Be(PutOutcome.CutoffFirst);
        result.FirstCutoff.Should().Be(CutoffKind.ProfitTake);
        result.HeldToExpiry.Should().Be(PutOutcome.ExpiredWorthless);
        result.Firings.Should().ContainEquivalentOf(new CutoffFiring(CutoffKind.ProfitTake, new DateOnly(2026, 3, 6), 0.02m));
    }

    [Fact]
    public void Of_ShouldIgnoreTheEntryDay_WhenTheBuyBackIsAtTheLevelThatDay()
    {
        var days = Path(option: (date, i) => date == Entered ? 0.90m : 1.50m);

        var result = PutFollowUp.Of(Put(days), followingDays: 10);

        result.Firings.Select(f => f.Kind).Should().NotContain(CutoffKind.ProfitTake);
    }

    [Fact]
    public void Of_ShouldPutStrikeTestedBeforeTheStop_WhenBothFireTheSameDay()
    {
        var hit = new DateOnly(2026, 3, 10);
        var days = Path(close: date => date >= hit ? 49m : 55m, option: (date, _) => date >= hit ? 6.50m : 2.00m);

        var result = PutFollowUp.Of(Put(days), followingDays: 10);

        result.FirstCutoff.Should().Be(CutoffKind.StrikeTested);
        result.Firings.Where(f => f.Kind is CutoffKind.StrikeTested or CutoffKind.StopLoss).Select(f => f.FiredOn)
            .Should().Equal(hit, hit);
    }

    [Fact]
    public void Of_ShouldPutStrikeTestedFirst_WhenItFiresBeforeAProfitTakeOnALaterDay()
    {
        // The underlying closes at the strike on Wednesday 2026-03-04 only; the put closes at the 1.00 buy-back from
        // Monday 2026-03-09. Strike tested fired first, though the profit-take comes first in CutoffKind order.
        var tested = new DateOnly(2026, 3, 4);
        var taken = new DateOnly(2026, 3, 9);
        var days = Path(close: date => date == tested ? 50m : 55m, option: (date, _) => date >= taken ? 1.00m : 1.50m);

        var result = PutFollowUp.Of(Put(days), followingDays: 10);

        result.Outcome.Should().Be(PutOutcome.CutoffFirst);
        result.FirstCutoff.Should().Be(CutoffKind.StrikeTested);
        result.Firings.Where(f => f.Kind is CutoffKind.ProfitTake or CutoffKind.StrikeTested).Select(f => (f.Kind, f.FiredOn))
            .Should().Equal((CutoffKind.ProfitTake, taken), (CutoffKind.StrikeTested, tested));
    }

    [Fact]
    public void Of_ShouldLeaveTheProfitTakeUnknown_OnADayThePutDidNotTrade()
    {
        // At the level only on 2026-03-06, a day with no trade; it next trades at the level on 2026-03-09.
        var days = Path(option: (date, _) => date == new DateOnly(2026, 3, 6) ? null : date >= new DateOnly(2026, 3, 9) ? 1.00m : 1.50m);

        var result = PutFollowUp.Of(Put(days), followingDays: 10);

        result.Firings.Single(f => f.Kind == CutoffKind.ProfitTake).FiredOn.Should().Be(new DateOnly(2026, 3, 9));
    }

    [Fact]
    public void Of_ShouldReadTheCloseBeforeExpiry_WhenExpiryDayHasNoBar()
    {
        var days = Path(close: date => date == new DateOnly(2026, 4, 3) ? 48m : 55m).Where(d => d.Date != Expiry).ToList();

        var result = PutFollowUp.Of(Put(days, new Cutoffs { RollWhenStrikeTested = false }), followingDays: 10);

        result.HeldToExpiry.Should().Be(PutOutcome.Assigned);
    }

    [Fact]
    public void Of_ShouldBeUnknown_WhenThePathStopsWellBeforeExpiry()
    {
        var days = Path().Where(d => d.Date <= new DateOnly(2026, 3, 27)).ToList();

        var result = PutFollowUp.Of(Put(days), followingDays: 10);

        result.HeldToExpiry.Should().Be(PutOutcome.Unknown);
        result.Outcome.Should().Be(PutOutcome.Unknown);
    }

    [Fact]
    public void Of_ShouldLeaveThePriceChangeNull_WhenThePathDoesNotReachThatFarAfterTheFiring()
    {
        var days = Path().Where(d => d.Date <= new DateOnly(2026, 3, 20)).ToList();

        var result = PutFollowUp.Of(Put(days), followingDays: 10);

        result.Firings.Single(f => f.Kind == CutoffKind.RollAtDaysToExpiry).PriceChangeAfter.Should().BeNull();
    }

    [Fact]
    public void Of_ShouldFollowNothing_WhenThePathIsEmpty()
    {
        var result = PutFollowUp.Of(Put([]), followingDays: 10);

        result.Should().BeEquivalentTo(new PutFollowUpResult(PutOutcome.Unknown, PutOutcome.Unknown, null, [], []));
    }

    [Fact]
    public void Of_ShouldMeasureEveryCutoff_WhenThePathReachesExpiryWithThePutsCloses() =>
        PutFollowUp.Of(Put(Path()), followingDays: 10).Measured.Should().Equal(
            CutoffKind.ProfitTake, CutoffKind.RollAtDaysToExpiry, CutoffKind.StrikeTested, CutoffKind.StopLoss);

    [Fact]
    public void Of_ShouldNotMeasureTheProfitTakeOrTheStop_WhenThePutNeverTraded()
    {
        var result = PutFollowUp.Of(Put(Path(option: (_, _) => null)), followingDays: 10);

        result.HeldToExpiry.Should().Be(PutOutcome.ExpiredWorthless);
        result.Measured.Should().Equal(CutoffKind.RollAtDaysToExpiry, CutoffKind.StrikeTested);
    }

    [Fact]
    public void Of_ShouldNotMeasureStrikeTested_WhenTheRuleSetDoesNotUseIt() =>
        PutFollowUp.Of(Put(Path(), new Cutoffs { RollWhenStrikeTested = false }), followingDays: 10).Measured
            .Should().Equal(CutoffKind.ProfitTake, CutoffKind.RollAtDaysToExpiry, CutoffKind.StopLoss);

    [Fact]
    public void Of_ShouldMeasureNothing_WhenThePathEndsBeforeExpiry()
    {
        // The roll fired on 2026-03-16; the path stops on 2026-03-20, so the others could still have fired after it.
        // Counting only what fired would add to a hit rate's numerator and base together, pushing it toward 100%.
        var days = Path().Where(d => d.Date <= new DateOnly(2026, 3, 20)).ToList();

        var result = PutFollowUp.Of(Put(days), followingDays: 10);

        result.HeldToExpiry.Should().Be(PutOutcome.Unknown);
        result.Firings.Select(f => f.Kind).Should().Contain(CutoffKind.RollAtDaysToExpiry);
        result.Measured.Should().BeEmpty();
    }
}
