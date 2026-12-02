using FakeItEasy;
using FluentAssertions;
using MarqSpec.WheelStrategyDashboard.Api.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;
using MarqSpec.WheelStrategyDashboard.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using ProviderRight = MarqSpec.WheelStrategyDashboard.Providers.OptionRight;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Positions;

public sealed class MarketCyclePricesTests
{
    private static readonly Ticker Syn = Ticker.Parse("SYN");
    private static readonly DateOnly OpenedOn = new(2026, 3, 2);
    private static readonly DateOnly Expiry = new(2026, 3, 20);
    private static readonly DateTimeOffset Quoted = new(2026, 3, 10, 15, 0, 0, TimeSpan.Zero);
    private static readonly Provenance Delayed = new("synthetic", Freshness.Delayed, Quoted);
    private static readonly OpenOption Put = new(Core.Wheel.OptionRight.Put, 110m, Expiry, 1, 2.10m);

    private readonly IMarketDataProvider _market = A.Fake<IMarketDataProvider>();

    private MarketCyclePrices Sut() => new(_market, NullLogger<MarketCyclePrices>.Instance);

    private static OptionChainEntry Contract(ProviderRight right, decimal strike, decimal? ask, decimal? last) => new(
        OptionSymbol.Create(Syn, Expiry, right, strike), Syn, Expiry, right, strike, null, ask, last, null, null, null, null, null, null, Delayed);

    [Fact]
    public async Task GetAsync_ShouldReadTheLastTradeTheOpenOptionsAskAndTheOpeningClose_WhenTheProviderAnswers()
    {
        A.CallTo(() => _market.GetLatestStockQuoteAsync(Syn, A<CancellationToken>._))
            .Returns(new StockQuote(Syn, 108m, 109m, 108.6m, Quoted, Delayed));
        A.CallTo(() => _market.GetOptionChainAsync(Syn, Expiry, A<CancellationToken>._))
            .Returns([Contract(ProviderRight.Call, 110m, 0.20m, null), Contract(ProviderRight.Put, 110m, 2.40m, 2.30m)]);
        A.CallTo(() => _market.GetDailyBarsAsync(Syn, OpenedOn, OpenedOn, A<CancellationToken>._))
            .Returns([new DailyBar(Syn, OpenedOn, 112m, 114m, 111m, 113.5m, 1000, Delayed)]);

        var prices = await Sut().GetAsync(new CyclePriceRequest("SYN", OpenedOn, Put, NeedsEntry: true), CancellationToken.None);

        prices.Should().Be(new CyclePrices(
            new PricePoint(108.6m, DataFreshness.Delayed, Quoted),
            new PricePoint(2.40m, DataFreshness.Delayed, Quoted),
            new PricePoint(113.5m, DataFreshness.Delayed, Quoted)));
    }

    [Fact]
    public async Task GetAsync_ShouldFallBackToTheMidAndTheLastTrade_WhenThereIsNoLastTradeOrAsk()
    {
        A.CallTo(() => _market.GetLatestStockQuoteAsync(Syn, A<CancellationToken>._))
            .Returns(new StockQuote(Syn, 108m, 109m, null, null, Delayed));
        A.CallTo(() => _market.GetOptionChainAsync(Syn, Expiry, A<CancellationToken>._))
            .Returns([Contract(ProviderRight.Put, 110m, null, 2.30m)]);

        var prices = await Sut().GetAsync(new CyclePriceRequest("SYN", OpenedOn, Put, NeedsEntry: false), CancellationToken.None);

        prices.Underlying!.Value.Should().Be(108.5m);
        prices.OptionBuyBack!.Value.Should().Be(2.30m);
        prices.Entry.Should().BeNull();
        A.CallTo(() => _market.GetDailyBarsAsync(A<Ticker>._, A<DateOnly>._, A<DateOnly>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task GetAsync_ShouldLeaveEachPriceNull_WhenTheProviderFails()
    {
        A.CallTo(() => _market.GetLatestStockQuoteAsync(Syn, A<CancellationToken>._))
            .ThrowsAsync(new MarketDataException(MarketDataErrorKind.Unavailable, "down"));
        A.CallTo(() => _market.GetOptionChainAsync(Syn, Expiry, A<CancellationToken>._))
            .ThrowsAsync(new MarketDataException(MarketDataErrorKind.RateLimited, "slow down"));
        A.CallTo(() => _market.GetDailyBarsAsync(Syn, OpenedOn, OpenedOn, A<CancellationToken>._)).Returns([]);

        var prices = await Sut().GetAsync(new CyclePriceRequest("SYN", OpenedOn, Put, NeedsEntry: true), CancellationToken.None);

        prices.Should().Be(CyclePrices.None);
    }

    [Fact]
    public async Task GetAsync_ShouldNotReadTheChain_WhenNoOptionIsOpen()
    {
        A.CallTo(() => _market.GetLatestStockQuoteAsync(Syn, A<CancellationToken>._))
            .Returns(new StockQuote(Syn, null, null, 108.6m, Quoted, Delayed));

        var prices = await Sut().GetAsync(new CyclePriceRequest("SYN", OpenedOn, null, NeedsEntry: false), CancellationToken.None);

        prices.OptionBuyBack.Should().BeNull();
        A.CallTo(() => _market.GetOptionChainAsync(A<Ticker>._, A<DateOnly>._, A<CancellationToken>._)).MustNotHaveHappened();
    }
}
