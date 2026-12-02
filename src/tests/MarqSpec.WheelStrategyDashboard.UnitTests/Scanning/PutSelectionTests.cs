using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.Scanning;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Scanning;

// reference: REQUIREMENTS.md FR-2 (D-4, budget fit), FR-3 (best put per ticker);
public class PutSelectionTests
{
    private static readonly DateOnly AsOf = new(2026, 12, 1);
    private static readonly DateOnly In38Days = AsOf.AddDays(38);
    private static readonly DateOnly In45Days = AsOf.AddDays(45);
    private static readonly DateTimeOffset QuotedAt = new(2026, 12, 1, 15, 30, 0, TimeSpan.Zero);
    private static readonly EntryRules Rules = RuleSet.Default.Entry;

    // A put meeting every default rule: delta -0.25, open interest 500, mid 2.00 on a 5% spread.
    private static PutQuote Put(decimal strike, DateOnly? expiry = null, decimal bid = 1.95m, decimal ask = 2.05m,
        decimal? delta = -0.25m, long? openInterest = 500) =>
        new($"P{strike}", strike, expiry ?? In38Days, bid, ask, delta, openInterest, Volume: 40, QuotedAt);

    [Fact]
    public void Best_ShouldChooseTheHighestAnnualizedReturn_AmongThePutsThatMeetEveryRule()
    {
        var puts = new[] { Put(100m, bid: 1.95m, ask: 2.05m), Put(95m, bid: 1.90m, ask: 2.00m), Put(90m, bid: 1.00m, ask: 1.10m) };

        var best = PutSelection.Best(puts, AsOf, cash: 50_000m, Rules);

        // 1.95 × 100 ÷ 9,500 × 365 ÷ 38 beats 2.00 × 100 ÷ 10,000 × 365 ÷ 38.
        best!.Put.Strike.Should().Be(95m);
    }

    [Fact]
    public void Best_ShouldCarryEveryInputTheChoiceWasMadeOn()
    {
        var best = PutSelection.Best([Put(100m)], AsOf, cash: 50_000m, Rules)!;

        best.DaysToExpiry.Should().Be(38);
        best.PremiumPerShare.Should().Be(2.00m);
        best.SpreadPercent.Should().Be(5m);
        best.Collateral.Should().Be(10_000m);
        best.ProjectedAnnualizedReturn.Should().Be(200m / 10_000m * 365m / 38m);
    }

    // D-4: 100 × strike ≤ cash, so a put whose collateral is exactly the cash is listed.
    [Fact]
    public void Best_ShouldListThePut_WhenItsCollateralIsExactlyTheCash()
    {
        var best = PutSelection.Best([Put(100m)], AsOf, cash: 10_000m, Rules);

        best!.Collateral.Should().Be(10_000m);
    }

    [Fact]
    public void Best_ShouldListNothing_WhenEveryPutNeedsMoreThanTheCash()
    {
        var best = PutSelection.Best([Put(100m), Put(105m)], AsOf, cash: 9_999.99m, Rules);

        best.Should().BeNull();
    }

    [Theory]
    [InlineData(-0.35)]
    [InlineData(-0.15)]
    public void Best_ShouldNeverChooseAPutThatFailsARule_EvenWhenItPaysMore(double delta)
    {
        var failing = Put(100m, bid: 4.00m, ask: 4.10m, delta: (decimal)delta);
        var passing = Put(95m);

        PutSelection.Best([failing, passing], AsOf, cash: 50_000m, Rules)!.Put.Strike.Should().Be(95m);
    }

    [Fact]
    public void Best_ShouldSkipAPut_WhoseDeltaOrOpenInterestTheVendorDidNotGive()
    {
        var best = PutSelection.Best([Put(100m, delta: null), Put(95m, openInterest: null)], AsOf, cash: 50_000m, Rules);

        best.Should().BeNull();
    }

    [Fact]
    public void Best_ShouldSkipAPut_OutsideTheDaysToExpiryRange()
    {
        var best = PutSelection.Best([Put(100m, expiry: AsOf.AddDays(29)), Put(100m, expiry: AsOf.AddDays(46))],
            AsOf, cash: 50_000m, Rules);

        best.Should().BeNull();
    }

    [Fact]
    public void Best_ShouldListNothing_WhenThereAreNoPuts()
    {
        PutSelection.Best([], AsOf, cash: 50_000m, Rules).Should().BeNull();
    }

    // The same inputs always give the same pick: a tie goes to the larger open interest, then the nearer expiry,
    // then the lower strike.
    [Fact]
    public void Best_ShouldBreakATieOnOpenInterestThenExpiryThenStrike()
    {
        var a = Put(100m, openInterest: 500);
        var b = Put(100m, openInterest: 900) with { Symbol = "B" };
        PutSelection.Best([a, b], AsOf, 50_000m, Rules)!.Put.Symbol.Should().Be("B");

        // 1.90 over 38 days and 2.25 over 45 days on one strike annualize to the same return.
        var near = Put(100m, bid: 1.85m, ask: 1.95m) with { Symbol = "NEAR" };
        var far = Put(100m, expiry: In45Days, bid: 2.20m, ask: 2.30m) with { Symbol = "FAR" };
        PutSelection.Best([far, near], AsOf, 50_000m, Rules)!.Put.Symbol.Should().Be("NEAR");

        // 2.00 on a 100 strike and 1.00 on a 50 strike tie as well.
        var high = Put(100m) with { Symbol = "HIGH" };
        var low = Put(50m, bid: 0.975m, ask: 1.025m) with { Symbol = "LOW" };
        PutSelection.Best([high, low], AsOf, 50_000m, Rules)!.Put.Symbol.Should().Be("LOW");
    }

    [Theory]
    [InlineData("10", null, "10", true)]
    [InlineData("10", null, "9.99", false)]
    [InlineData(null, "250", "250", true)]
    [InlineData(null, "250", "250.01", false)]
    [InlineData(null, null, "1000", true)]
    public void AllowsSharePrice_ShouldHoldBothEnds_AsInclusive(string? min, string? max, string price, bool allowed)
    {
        var filter = new ScanFilter
        {
            Version = 1,
            Cash = 1_000m,
            MinSharePrice = Money(min),
            MaxSharePrice = Money(max),
        };

        filter.AllowsSharePrice(Money(price)!.Value).Should().Be(allowed);
    }

    private static decimal? Money(string? value) =>
        value is null ? null : decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
