using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Providers.Synthetic;

// UC-5, FR-16, FR-17, NFR-5: a deterministic market, every value SIMULATED, a missing value null.
public class SyntheticMarketDataProviderTests
{
    // Friday 2026-11-27, 18:00 UTC: a session in progress.
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 18, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 11, 27);
    private static readonly DateOnly ListedExpiry = new(2027, 1, 8);

    private static SyntheticMarketDataProvider CreateProvider(int seed = 7, DateTimeOffset? now = null)
    {
        var clock = A.Fake<TimeProvider>();
        A.CallTo(() => clock.GetUtcNow()).Returns(now ?? Now);
        return new SyntheticMarketDataProvider(Options.Create(new SyntheticMarketOptions { Seed = seed }), clock);
    }

    private static async Task<Ticker> FirstTickerAsync(SyntheticMarketDataProvider provider) =>
        (await provider.GetOptionableAssetsAsync(CancellationToken.None))[0].Ticker;

    [Fact]
    public async Task GetOptionableAssetsAsync_ShouldLabelEveryAssetSimulated_WhenTheUniverseIsListed()
    {
        var assets = await CreateProvider().GetOptionableAssetsAsync(CancellationToken.None);

        assets.Should().NotBeEmpty();
        assets.Should().OnlyContain(a => a.Provenance.Freshness == Freshness.Simulated && a.Provenance.Source == "synthetic");
        assets.Select(a => a.Ticker.Value).Should().BeInAscendingOrder(StringComparer.Ordinal);
    }

    [Fact]
    public async Task GetDailyBarsAsync_ShouldReturnTheSameBars_WhenTheSeedIsTheSame()
    {
        var first = CreateProvider(seed: 11);
        var second = CreateProvider(seed: 11);
        var ticker = await FirstTickerAsync(first);

        var a = await first.GetDailyBarsAsync(ticker, Today.AddDays(-60), Today, CancellationToken.None);
        var b = await second.GetDailyBarsAsync(ticker, Today.AddDays(-60), Today, CancellationToken.None);

        a.Should().NotBeEmpty();
        a.Should().Equal(b);
    }

    [Fact]
    public async Task GetDailyBarsAsync_ShouldReturnOtherCloses_WhenTheSeedDiffers()
    {
        var ticker = await FirstTickerAsync(CreateProvider());

        var a = await CreateProvider(seed: 1).GetDailyBarsAsync(ticker, Today.AddDays(-30), Today, CancellationToken.None);
        var b = await CreateProvider(seed: 2).GetDailyBarsAsync(ticker, Today.AddDays(-30), Today, CancellationToken.None);

        a.Select(x => x.Close).Should().NotEqual(b.Select(x => x.Close));
    }

    [Fact]
    public async Task GetDailyBarsAsync_ShouldGiveTheSameBar_WhenTheRangeAroundItChanges()
    {
        var provider = CreateProvider();
        var ticker = await FirstTickerAsync(provider);
        var day = new DateOnly(2025, 6, 2);

        var narrow = await provider.GetDailyBarsAsync(ticker, day, day, CancellationToken.None);
        var wide = await provider.GetDailyBarsAsync(ticker, day.AddDays(-200), day.AddDays(10), CancellationToken.None);

        narrow.Should().ContainSingle().Which.Should().Be(wide.Single(b => b.Date == day));
    }

    [Fact]
    public async Task GetDailyBarsAsync_ShouldSkipWeekends_WhenTheRangeSpansThem()
    {
        var provider = CreateProvider();
        var bars = await provider.GetDailyBarsAsync(await FirstTickerAsync(provider), new DateOnly(2026, 11, 2),
            new DateOnly(2026, 11, 15), CancellationToken.None);

        bars.Should().HaveCount(10);
        bars.Should().OnlyContain(b => b.Date.DayOfWeek != DayOfWeek.Saturday && b.Date.DayOfWeek != DayOfWeek.Sunday);
        bars.Select(b => b.Date).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task GetDailyBarsAsync_ShouldEndAtToday_WhenTheRangeRunsIntoTheFuture()
    {
        var provider = CreateProvider();
        var bars = await provider.GetDailyBarsAsync(await FirstTickerAsync(provider), Today.AddDays(-3), Today.AddDays(30),
            CancellationToken.None);

        bars.Max(b => b.Date).Should().Be(Today);
    }

    [Fact]
    public async Task GetDailyBarsAsync_ShouldKeepEveryPriceInsideItsRange_WhenBarsAreGenerated()
    {
        var provider = CreateProvider();
        var bars = await provider.GetDailyBarsAsync(await FirstTickerAsync(provider), Today.AddDays(-365), Today,
            CancellationToken.None);

        bars.Should().OnlyContain(b => b.Low <= b.Open && b.Low <= b.Close && b.High >= b.Open && b.High >= b.Close
            && b.Low > 0 && b.Volume > 0);
        bars.Should().OnlyContain(b => b.Provenance.Freshness == Freshness.Simulated);
    }

    [Fact]
    public async Task GetDailyBarsAsync_ShouldReturnEmpty_WhenTheTickerIsNotInTheUniverse()
    {
        var bars = await CreateProvider().GetDailyBarsAsync(Ticker.Parse("NOPE"), Today.AddDays(-10), Today,
            CancellationToken.None);

        bars.Should().BeEmpty();
    }

    [Fact]
    public async Task GetDailyBarsAsync_ShouldThrowArgumentException_WhenTheRangeIsReversed()
    {
        var provider = CreateProvider();
        var ticker = await FirstTickerAsync(provider);

        var act = () => provider.GetDailyBarsAsync(ticker, Today, Today.AddDays(-1), CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task GetDailyBarsAsync_ShouldThrowOperationCanceled_WhenTheTokenIsCancelled()
    {
        var provider = CreateProvider();
        var ticker = await FirstTickerAsync(provider);

        var act = () => provider.GetDailyBarsAsync(ticker, Today.AddDays(-10), Today, new CancellationToken(canceled: true));

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task GetLatestStockQuoteAsync_ShouldQuoteAroundTodaysClose_WhenTheTickerIsListed()
    {
        var provider = CreateProvider();
        var ticker = await FirstTickerAsync(provider);
        var todaysBar = (await provider.GetDailyBarsAsync(ticker, Today, Today, CancellationToken.None)).Single();

        var quote = await provider.GetLatestStockQuoteAsync(ticker, CancellationToken.None);

        quote.Last.Should().Be(todaysBar.Close);
        quote.Bid.Should().BeLessThan(quote.Ask!.Value);
        quote.Provenance.Should().Be(new Provenance("synthetic", Freshness.Simulated, Now));
    }

    [Fact]
    public async Task GetLatestStockQuoteAsync_ShouldReturnNulls_WhenTheTickerIsNotInTheUniverse()
    {
        var quote = await CreateProvider().GetLatestStockQuoteAsync(Ticker.Parse("NOPE"), CancellationToken.None);

        quote.Should().BeEquivalentTo(new { Bid = (decimal?)null, Ask = (decimal?)null, Last = (decimal?)null, LastTradeAt = (DateTimeOffset?)null });
    }

    [Fact]
    public async Task GetOptionChainAsync_ShouldListCallsAndPutsForTheExpiry_WhenTheExpiryIsAListedFriday()
    {
        var provider = CreateProvider();
        var ticker = await FirstTickerAsync(provider);

        var chain = await provider.GetOptionChainAsync(ticker, ListedExpiry, CancellationToken.None);

        chain.Should().NotBeEmpty();
        chain.Should().OnlyContain(e => e.Underlying == ticker && e.Expiry == ListedExpiry
            && e.Symbol.Expiry == ListedExpiry && e.Symbol.Strike == e.Strike && e.Symbol.Right == e.Right);
        chain.Select(e => e.Right).Distinct().Should().BeEquivalentTo([OptionRight.Call, OptionRight.Put]);
        chain.Should().BeInAscendingOrder(e => e.Strike).And.OnlyHaveUniqueItems(e => e.Symbol);
    }

    [Fact]
    public async Task GetOptionChainAsync_ShouldKeepDeltaOnTheRightSide_WhenTheRightIsAPutOrACall()
    {
        var provider = CreateProvider();
        var chain = await provider.GetOptionChainAsync(await FirstTickerAsync(provider), ListedExpiry, CancellationToken.None);

        chain.Where(e => e.Right == OptionRight.Put).Should().OnlyContain(e => e.Delta >= -1m && e.Delta <= 0m);
        chain.Where(e => e.Right == OptionRight.Call).Should().OnlyContain(e => e.Delta >= 0m && e.Delta <= 1m);
        chain.Should().OnlyContain(e => e.ImpliedVolatility > 0m);
    }

    [Fact]
    public async Task GetOptionChainAsync_ShouldNeverCrossTheQuote_WhenQuotesAreGenerated()
    {
        var provider = CreateProvider();
        var chain = await provider.GetOptionChainAsync(await FirstTickerAsync(provider), ListedExpiry, CancellationToken.None);

        chain.Should().OnlyContain(e => e.Ask > 0m && (e.Bid == null || e.Bid < e.Ask));
    }

    [Fact]
    public async Task GetOptionChainAsync_ShouldReportNoBidAsNull_WhenAContractIsTooCheapToBidFor()
    {
        var provider = CreateProvider();
        // One week out, the far strikes are worth a fraction of a cent.
        var chain = await provider.GetOptionChainAsync(await FirstTickerAsync(provider), new DateOnly(2026, 12, 4),
            CancellationToken.None);

        chain.Should().NotContain(e => e.Bid == 0m);
        chain.Should().Contain(e => e.Bid == null);
    }

    [Fact]
    public async Task GetOptionChainAsync_ShouldLeaveTradeFieldsNull_WhenAContractHasNotTraded()
    {
        var provider = CreateProvider();
        var chain = await provider.GetOptionChainAsync(await FirstTickerAsync(provider), ListedExpiry, CancellationToken.None);

        var untraded = chain.Where(e => e.Last is null).ToList();
        untraded.Should().NotBeEmpty();
        untraded.Should().OnlyContain(e => e.Volume == null && e.LastTradeAt == null);
        chain.Should().NotContain(e => e.Last == 0m || e.Volume == 0 || e.OpenInterest == 0);
    }

    [Fact]
    public async Task GetOptionChainAsync_ShouldLabelEveryEntrySimulatedAsOfNow_WhenTheChainIsRead()
    {
        var provider = CreateProvider();
        var chain = await provider.GetOptionChainAsync(await FirstTickerAsync(provider), ListedExpiry, CancellationToken.None);

        chain.Should().OnlyContain(e => e.Provenance == new Provenance("synthetic", Freshness.Simulated, Now));
    }

    [Fact]
    public async Task GetOptionChainAsync_ShouldReturnTheSameChain_WhenTheSeedIsTheSame()
    {
        var first = CreateProvider(seed: 5);
        var ticker = await FirstTickerAsync(first);

        var a = await first.GetOptionChainAsync(ticker, ListedExpiry, CancellationToken.None);
        var b = await CreateProvider(seed: 5).GetOptionChainAsync(ticker, ListedExpiry, CancellationToken.None);

        a.Should().Equal(b);
    }

    [Theory]
    [InlineData("2027-01-07")] // a Thursday
    [InlineData("2026-11-20")] // a Friday already past
    [InlineData("2028-12-29")] // a Friday too far out to be listed
    public async Task GetOptionChainAsync_ShouldReturnEmpty_WhenNoContractIsListedForTheExpiry(string expiry)
    {
        var provider = CreateProvider();

        var chain = await provider.GetOptionChainAsync(await FirstTickerAsync(provider), DateOnly.Parse(expiry,
            System.Globalization.CultureInfo.InvariantCulture), CancellationToken.None);

        chain.Should().BeEmpty();
    }

    [Fact]
    public async Task GetOptionChainAsync_ShouldReturnEmpty_WhenTheUnderlyingIsNotInTheUniverse()
    {
        var chain = await CreateProvider().GetOptionChainAsync(Ticker.Parse("NOPE"), ListedExpiry, CancellationToken.None);

        chain.Should().BeEmpty();
    }

    [Fact]
    public async Task GetOptionBarsAsync_ShouldOmitDaysWithoutTrades_WhenAContractIsReplayed()
    {
        var provider = CreateProvider();
        var ticker = await FirstTickerAsync(provider);
        var contract = (await provider.GetOptionChainAsync(ticker, ListedExpiry, CancellationToken.None))
            .Where(e => e.Right == OptionRight.Put).OrderBy(e => Math.Abs(e.Delta!.Value + 0.3m)).First().Symbol;

        var bars = await provider.GetOptionBarsAsync(contract, Today.AddDays(-120), Today, CancellationToken.None);
        var businessDays = Enumerable.Range(0, 121).Select(i => Today.AddDays(-120 + i))
            .Count(d => d.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday);

        bars.Should().NotBeEmpty();
        bars.Count.Should().BeLessThan(businessDays);
        bars.Should().OnlyContain(b => b.Symbol == contract && b.Volume > 0 && b.TradeCount > 0 && b.Close > 0m
            && b.Low <= b.Close && b.High >= b.Close && b.Date <= Today);
        bars.Select(b => b.Date).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task GetOptionBarsAsync_ShouldStopAtExpiry_WhenTheRangeRunsPastIt()
    {
        var provider = CreateProvider(now: new DateTimeOffset(2027, 3, 1, 18, 0, 0, TimeSpan.Zero));
        var ticker = await FirstTickerAsync(provider);
        var expiry = new DateOnly(2027, 1, 15);
        var spot = (await provider.GetDailyBarsAsync(ticker, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1),
            CancellationToken.None)).Single().Close;
        var contract = OptionSymbol.Create(ticker, expiry, OptionRight.Put, decimal.Round(spot));

        var bars = await provider.GetOptionBarsAsync(contract, new DateOnly(2026, 12, 1), new DateOnly(2027, 2, 26),
            CancellationToken.None);

        bars.Should().NotBeEmpty();
        bars.Max(b => b.Date).Should().BeOnOrBefore(expiry);
    }

    [Fact]
    public async Task GetOptionBarsAsync_ShouldReturnEmpty_WhenTheRootIsNotInTheUniverse()
    {
        var contract = OptionSymbol.Parse("NOPE270108P00050000");

        var bars = await CreateProvider().GetOptionBarsAsync(contract, Today.AddDays(-30), Today, CancellationToken.None);

        bars.Should().BeEmpty();
    }

    [Fact]
    public async Task GetOptionContractsAsync_ShouldListEveryFridayInRange_WhenTheRangeSpansExpiredAndLiveExpiries()
    {
        var provider = CreateProvider();
        var ticker = await FirstTickerAsync(provider);

        var contracts = await provider.GetOptionContractsAsync(ticker, new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 31),
            CancellationToken.None);

        contracts.Select(c => c.Expiry).Distinct().Should().Equal(Enumerable.Range(0, 13).Select(w => new DateOnly(2026, 10, 2).AddDays(7 * w)));
        contracts.Should().OnlyContain(c => c.Underlying == ticker && c.Symbol.Expiry == c.Expiry && c.Symbol.Strike == c.Strike
            && c.Symbol.Right == c.Right && c.Provenance.Freshness == Freshness.Simulated);
        contracts.Select(c => c.Symbol).Should().OnlyHaveUniqueItems();
        contracts.Should().BeInAscendingOrder(c => c.Expiry);
    }

    [Fact]
    public async Task GetOptionContractsAsync_ShouldCoverEveryCloseSinceListing_WhenAnExpiredFridayIsListed()
    {
        var provider = CreateProvider();
        var ticker = await FirstTickerAsync(provider);
        var expiry = new DateOnly(2026, 6, 5);
        var bars = await provider.GetDailyBarsAsync(ticker, expiry.AddDays(-400), expiry, CancellationToken.None);

        var strikes = (await provider.GetOptionContractsAsync(ticker, expiry, expiry, CancellationToken.None))
            .Where(c => c.Right == OptionRight.Put).Select(c => c.Strike).ToList();

        strikes.Should().BeInAscendingOrder();
        strikes.Min().Should().BeLessThanOrEqualTo(bars.Min(b => b.Close) * 0.75m);
        strikes.Max().Should().BeGreaterThanOrEqualTo(bars.Max(b => b.Close) * 1.25m);
    }

    [Fact]
    public async Task GetOptionContractsAsync_ShouldListContractsThatTraded_WhenAnExpiredContractIsReplayed()
    {
        var provider = CreateProvider();
        var ticker = await FirstTickerAsync(provider);
        var expiry = new DateOnly(2026, 6, 5);
        var spot = (await provider.GetDailyBarsAsync(ticker, expiry.AddDays(-35), expiry.AddDays(-35), CancellationToken.None))[0].Close;
        var contract = (await provider.GetOptionContractsAsync(ticker, expiry, expiry, CancellationToken.None))
            .Where(c => c.Right == OptionRight.Put).MinBy(c => Math.Abs(c.Strike - spot))!;

        var bars = await provider.GetOptionBarsAsync(contract.Symbol, expiry.AddDays(-35), expiry, CancellationToken.None);

        bars.Should().NotBeEmpty();
    }

    [Fact]
    public async Task GetOptionContractsAsync_ShouldStopAtTheLastListedFriday_WhenTheRangeRunsPastIt()
    {
        var provider = CreateProvider();
        var ticker = await FirstTickerAsync(provider);

        var contracts = await provider.GetOptionContractsAsync(ticker, Today, Today.AddDays(800), CancellationToken.None);

        contracts.Max(c => c.Expiry).Should().BeOnOrBefore(Today.AddDays(400));
    }

    [Fact]
    public async Task GetOptionContractsAsync_ShouldReturnEmpty_WhenTheUnderlyingIsNotInTheUniverse()
    {
        var contracts = await CreateProvider().GetOptionContractsAsync(Ticker.Parse("ZZZZ"), Today, Today.AddDays(30),
            CancellationToken.None);

        contracts.Should().BeEmpty();
    }

    [Fact]
    public async Task GetCorporateActionsAsync_ShouldListQuarterlyDividendsInRange_WhenATickerPaysThem()
    {
        var provider = CreateProvider();
        var assets = await provider.GetOptionableAssetsAsync(CancellationToken.None);
        var first = new DateOnly(2025, 1, 1);
        var last = new DateOnly(2025, 12, 31);

        var actions = await Task.WhenAll(assets.Select(a =>
            provider.GetCorporateActionsAsync(a.Ticker, first, last, CancellationToken.None)));

        var dividends = actions.SelectMany(a => a.Dividends).ToList();
        dividends.Should().NotBeEmpty();
        dividends.Should().OnlyContain(d => d.CashPerShare > 0m && d.ExDate >= first && d.ExDate <= last
            && d.PayableDate > d.ExDate && d.Provenance.Freshness == Freshness.Simulated);
        actions.Where(a => a.Dividends.Count > 0).Should().OnlyContain(a => a.Dividends.Count == 4);
        actions.Should().OnlyContain(a => a.Splits.Count == 0);
    }

    // --- the calendar (FR-4, D-29) ---

    [Fact]
    public async Task GetMarketCalendarAsync_ShouldLeaveOutHolidaysAndCloseEarly_WhenThanksgivingToNewYearIsRead()
    {
        var sessions = await CreateProvider().GetMarketCalendarAsync(new DateOnly(2026, 11, 23), new DateOnly(2027, 1, 4),
            CancellationToken.None);
        var byDate = sessions.ToDictionary(s => s.Date);

        byDate.Should().NotContainKey(new DateOnly(2026, 11, 26), "Thanksgiving, the fourth Thursday of November");
        byDate.Should().NotContainKey(new DateOnly(2026, 12, 25), "Christmas Day");
        byDate.Should().NotContainKey(new DateOnly(2027, 1, 1), "New Year's Day");
        byDate.Should().NotContainKey(new DateOnly(2026, 11, 28), "a Saturday");
        byDate[new DateOnly(2026, 11, 27)].Close.Should().Be(new TimeOnly(13, 0), "the day after Thanksgiving closes early");
        byDate[new DateOnly(2026, 12, 24)].Close.Should().Be(new TimeOnly(13, 0), "Christmas Eve closes early");
        byDate[new DateOnly(2026, 12, 23)].Close.Should().Be(new TimeOnly(16, 0));
        sessions.Should().OnlyContain(s => s.Open == new TimeOnly(9, 30) && s.Provenance.Freshness == Freshness.Simulated);
        sessions.Select(s => s.Date).Should().BeInAscendingOrder();
        sessions.Should().HaveCount(28, "31 weekdays less Thanksgiving, Christmas Day and New Year's Day");
    }

    [Theory]
    [InlineData(2027, 7, 5, "Independence Day on a Sunday is observed on the Monday")]
    [InlineData(2027, 12, 24, "Christmas Day on a Saturday is observed on the Friday")]
    [InlineData(2027, 12, 31, "New Year's Day 2028 on a Saturday is observed on the Friday before")]
    [InlineData(2026, 7, 3, "Independence Day 2026 on a Saturday is observed on the Friday")]
    public async Task GetMarketCalendarAsync_ShouldMoveAWeekendHolidayToTheNearestWeekday_WhenItFallsOnAWeekend(
        int year, int month, int day, string because)
    {
        var date = new DateOnly(year, month, day);

        var sessions = await CreateProvider().GetMarketCalendarAsync(date.AddDays(-3), date.AddDays(3), CancellationToken.None);

        sessions.Select(s => s.Date).Should().NotContain(date, because);
    }

    [Fact]
    public async Task GetMarketCalendarAsync_ShouldThrowArgumentException_WhenTheRangeIsReversed()
    {
        var act = () => CreateProvider().GetMarketCalendarAsync(Today, Today.AddDays(-1), CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
    }
}
