using System.Net;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Alpaca;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Refit;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Providers.Alpaca;

// The adapter's mapping from Alpaca's payloads (FR-17, NFR-3), with both Refit clients faked. Payloads are
// synthetic, shaped as Alpaca's Market Data and Trading API references document them.
public class AlpacaMarketDataProviderTests
{
    private static readonly string SyntheticKeyId = SyntheticKeys.AlpacaKeyId("KEYID0006");
    private static readonly string SyntheticSecret = SyntheticKeys.AlpacaSecret("never-real-0006");

    private static readonly DateTimeOffset Now = new(2026, 11, 27, 18, 0, 0, TimeSpan.Zero);
    private static readonly Ticker Acme = Ticker.Parse("ACME");
    private static readonly DateOnly Expiry = new(2027, 1, 8);

    private readonly IAlpacaMarketDataApi _data = A.Fake<IAlpacaMarketDataApi>();
    private readonly IAlpacaReferenceApi _reference = A.Fake<IAlpacaReferenceApi>();
    private readonly List<string> _logged = [];

    private AlpacaMarketDataProvider CreateProvider(string stockFeed = "iex", string optionFeed = "indicative")
    {
        var clock = A.Fake<TimeProvider>();
        A.CallTo(() => clock.GetUtcNow()).Returns(Now);
        var logger = A.Fake<ILogger<AlpacaMarketDataProvider>>();
        A.CallTo(() => logger.IsEnabled(A<LogLevel>._)).Returns(true);
        A.CallTo(logger).Where(call => call.Method.Name == nameof(ILogger.Log))
            .Invokes(call => _logged.Add(string.Join(" | ", call.Arguments.Select(a => a?.ToString()))));
        var options = Options.Create(new AlpacaOptions
        {
            KeyId = SyntheticKeyId,
            SecretKey = SyntheticSecret,
            StockFeed = stockFeed,
            OptionFeed = optionFeed,
        });
        return new AlpacaMarketDataProvider(_data, _reference, options, clock, logger);
    }

    private static async Task<ApiException> ApiErrorAsync(HttpStatusCode status)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://data.example.test/x");
        using var response = new HttpResponseMessage(status) { Content = new StringContent("{}") };
        return await ApiException.Create(request, HttpMethod.Get, response, new RefitSettings());
    }

    private static AlpacaBar Bar(string time, decimal close, long volume = 1200) =>
        new(DateTimeOffset.Parse(time, System.Globalization.CultureInfo.InvariantCulture), close - 1, close + 1, close - 2, close, volume, 40, close);

    // --- optionable assets ---

    [Fact]
    public async Task GetOptionableAssetsAsync_ShouldAskForActiveUsEquitiesWithOptions_WhenItListsTheUniverse()
    {
        A.CallTo(() => _reference.GetAssetsAsync(A<string>._, A<string>._, A<string>._, A<CancellationToken>._))
            .Returns([]);

        await CreateProvider().GetOptionableAssetsAsync(CancellationToken.None);

        A.CallTo(() => _reference.GetAssetsAsync("active", "us_equity", "has_options", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task GetOptionableAssetsAsync_ShouldSkipSymbolsThatAreNotTickers_WhenAlpacaListsThem()
    {
        A.CallTo(() => _reference.GetAssetsAsync(A<string>._, A<string>._, A<string>._, A<CancellationToken>._))
            .Returns([
                new AlpacaAsset("GLBX", "Globex Synthetic", "NASDAQ", "us_equity", "active"),
                new AlpacaAsset("ACME", "Acme Synthetic", "NYSE", "us_equity", "active"),
                new AlpacaAsset("ACME/WS", "Acme Warrant", "NYSE", "us_equity", "active"),
            ]);

        var assets = await CreateProvider().GetOptionableAssetsAsync(CancellationToken.None);

        assets.Select(a => a.Ticker.Value).Should().Equal("ACME", "GLBX");
        assets.Should().OnlyContain(a => a.Provenance == new Provenance("alpaca", Freshness.Live, Now));
    }

    [Fact]
    public async Task GetOptionableAssetsAsync_ShouldDropAnythingButUsEquities_WhenAlpacaReturnsOtherClasses()
    {
        A.CallTo(() => _reference.GetAssetsAsync(A<string>._, A<string>._, A<string>._, A<CancellationToken>._))
            .Returns([
                new AlpacaAsset("ACME", "Acme Synthetic", "NYSE", "us_equity", "active"),
                new AlpacaAsset("SPXS", "Synthetic Index", "INDEX", "us_index", "active"),
            ]);

        var assets = await CreateProvider().GetOptionableAssetsAsync(CancellationToken.None);

        assets.Should().ContainSingle().Which.Ticker.Should().Be(Acme);
    }

    // --- latest stock quote ---

    [Fact]
    public async Task GetLatestStockQuoteAsync_ShouldMapTheQuoteAndTrade_WhenTheSnapshotHasBoth()
    {
        var quoteTime = Now.AddSeconds(-5);
        var tradeTime = Now.AddSeconds(-9);
        A.CallTo(() => _data.GetStockSnapshotAsync("ACME", "iex", A<CancellationToken>._))
            .Returns(new AlpacaStockSnapshot(new AlpacaTrade(tradeTime, 101.25m), new AlpacaQuote(quoteTime, 101.20m, 101.30m), null));

        var quote = await CreateProvider().GetLatestStockQuoteAsync(Acme, CancellationToken.None);

        quote.Should().Be(new StockQuote(Acme, 101.20m, 101.30m, 101.25m, tradeTime,
            new Provenance("alpaca", Freshness.Live, quoteTime)));
    }

    [Fact]
    public async Task GetLatestStockQuoteAsync_ShouldReturnNullNotZero_WhenAlpacaReportsNoActiveBidOrAsk()
    {
        A.CallTo(() => _data.GetStockSnapshotAsync(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns(new AlpacaStockSnapshot(null, new AlpacaQuote(Now, 0m, 0m), null));

        var quote = await CreateProvider().GetLatestStockQuoteAsync(Acme, CancellationToken.None);

        quote.Bid.Should().BeNull();
        quote.Ask.Should().BeNull();
        quote.Last.Should().BeNull();
        quote.LastTradeAt.Should().BeNull();
    }

    [Fact]
    public async Task GetLatestStockQuoteAsync_ShouldDropTheLastTrade_WhenAlpacaReportsItAtAZeroPrice()
    {
        var quoteTime = Now.AddSeconds(-5);
        A.CallTo(() => _data.GetStockSnapshotAsync(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns(new AlpacaStockSnapshot(new AlpacaTrade(Now.AddSeconds(-2), 0m), new AlpacaQuote(quoteTime, 101.20m, 101.30m), null));

        var quote = await CreateProvider().GetLatestStockQuoteAsync(Acme, CancellationToken.None);

        quote.Last.Should().BeNull();
        quote.LastTradeAt.Should().BeNull();
        quote.Bid.Should().Be(101.20m);
        quote.Provenance.AsOf.Should().Be(quoteTime);
    }

    [Fact]
    public async Task GetLatestStockQuoteAsync_ShouldBeAsOfNow_WhenTheSnapshotIsEmpty()
    {
        A.CallTo(() => _data.GetStockSnapshotAsync(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns(new AlpacaStockSnapshot(null, null, null));

        (await CreateProvider().GetLatestStockQuoteAsync(Acme, CancellationToken.None)).Provenance.AsOf.Should().Be(Now);
    }

    [Fact]
    public async Task GetLatestStockQuoteAsync_ShouldReturnNulls_WhenAlpacaDoesNotKnowTheTicker()
    {
        var notFound = await ApiErrorAsync(HttpStatusCode.NotFound);
        A.CallTo(() => _data.GetStockSnapshotAsync(A<string>._, A<string>._, A<CancellationToken>._)).ThrowsAsync(notFound);

        var quote = await CreateProvider().GetLatestStockQuoteAsync(Acme, CancellationToken.None);

        quote.Should().BeEquivalentTo(new { Bid = (decimal?)null, Ask = (decimal?)null, Last = (decimal?)null });
    }

    [Theory]
    [InlineData("iex", Freshness.Live)]
    [InlineData("sip", Freshness.Live)]
    [InlineData("delayed_sip", Freshness.Delayed)]
    public async Task GetLatestStockQuoteAsync_ShouldLabelTheFeedsFreshness_WhenAStockFeedIsConfigured(string feed,
        Freshness freshness)
    {
        A.CallTo(() => _data.GetStockSnapshotAsync(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns(new AlpacaStockSnapshot(null, new AlpacaQuote(Now, 1m, 2m), null));

        var quote = await CreateProvider(stockFeed: feed).GetLatestStockQuoteAsync(Acme, CancellationToken.None);

        quote.Provenance.Freshness.Should().Be(freshness);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, MarketDataErrorKind.Authentication)]
    [InlineData(HttpStatusCode.TooManyRequests, MarketDataErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, MarketDataErrorKind.Unavailable)]
    public async Task GetLatestStockQuoteAsync_ShouldThrowTheTypedError_WhenAlpacaFails(HttpStatusCode status,
        MarketDataErrorKind kind)
    {
        var error = await ApiErrorAsync(status);
        A.CallTo(() => _data.GetStockSnapshotAsync(A<string>._, A<string>._, A<CancellationToken>._)).ThrowsAsync(error);

        var act = () => CreateProvider().GetLatestStockQuoteAsync(Acme, CancellationToken.None);

        (await act.Should().ThrowAsync<MarketDataException>()).Which.Kind.Should().Be(kind);
    }

    [Fact]
    public async Task GetLatestStockQuoteAsync_ShouldLogTheFailureWithoutTheKeyOrSecret_WhenAlpacaRefusesTheKey()
    {
        var error = await ApiErrorAsync(HttpStatusCode.Unauthorized);
        A.CallTo(() => _data.GetStockSnapshotAsync(A<string>._, A<string>._, A<CancellationToken>._)).ThrowsAsync(error);

        var act = () => CreateProvider().GetLatestStockQuoteAsync(Acme, CancellationToken.None);
        await act.Should().ThrowAsync<MarketDataException>();

        _logged.Should().ContainSingle().Which.Should().Contain("Authentication");
        _logged.Should().NotContain(line => line.Contains(SyntheticKeyId) || line.Contains(SyntheticSecret));
    }

    // --- daily bars ---

    [Fact]
    public async Task GetDailyBarsAsync_ShouldFollowEveryPage_WhenAlpacaPaginates()
    {
        A.CallTo(() => _data.GetStockBarsAsync("ACME", "1Day", "2026-11-02", "2026-11-04", "raw", "iex", 10000, null, A<CancellationToken>._))
            .Returns(new AlpacaStockBarsResponse([Bar("2026-11-02T05:00:00Z", 100m)], "page-2"));
        A.CallTo(() => _data.GetStockBarsAsync("ACME", "1Day", "2026-11-02", "2026-11-04", "raw", "iex", 10000, "page-2", A<CancellationToken>._))
            .Returns(new AlpacaStockBarsResponse([Bar("2026-11-03T05:00:00Z", 101m), Bar("2026-11-04T05:00:00Z", 102m)], null));

        var bars = await CreateProvider().GetDailyBarsAsync(Acme, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 4),
            CancellationToken.None);

        bars.Select(b => (b.Date, b.Close)).Should().Equal(
            (new DateOnly(2026, 11, 2), 100m), (new DateOnly(2026, 11, 3), 101m), (new DateOnly(2026, 11, 4), 102m));
        bars[0].Provenance.Should().Be(new Provenance("alpaca", Freshness.Live, new DateTimeOffset(2026, 11, 2, 21, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public async Task GetDailyBarsAsync_ShouldAskForTheSipFeed_WhenTheStockFeedIsDelayedSip()
    {
        A.CallTo(() => _data.GetStockBarsAsync(A<string>._, A<string>._, A<string>._, A<string>._, A<string>._, A<string>._,
            A<int>._, A<string?>._, A<CancellationToken>._)).Returns(new AlpacaStockBarsResponse(null, null));

        var bars = await CreateProvider(stockFeed: "delayed_sip").GetDailyBarsAsync(Acme, new DateOnly(2026, 11, 2),
            new DateOnly(2026, 11, 4), CancellationToken.None);

        bars.Should().BeEmpty();
        A.CallTo(() => _data.GetStockBarsAsync(A<string>._, A<string>._, A<string>._, A<string>._, A<string>._, "sip",
            A<int>._, A<string?>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task GetDailyBarsAsync_ShouldStopWithAnInvalidResponse_WhenThePagesNeverEnd()
    {
        A.CallTo(() => _data.GetStockBarsAsync(A<string>._, A<string>._, A<string>._, A<string>._, A<string>._, A<string>._,
            A<int>._, A<string?>._, A<CancellationToken>._)).Returns(new AlpacaStockBarsResponse([], "again"));

        var act = () => CreateProvider().GetDailyBarsAsync(Acme, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 4),
            CancellationToken.None);

        (await act.Should().ThrowAsync<MarketDataException>()).Which.Kind.Should().Be(MarketDataErrorKind.InvalidResponse);
    }

    [Fact]
    public async Task GetDailyBarsAsync_ShouldThrowArgumentException_WhenTheRangeIsReversed()
    {
        var act = () => CreateProvider().GetDailyBarsAsync(Acme, new DateOnly(2026, 11, 4), new DateOnly(2026, 11, 2),
            CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        A.CallTo(_data).MustNotHaveHappened();
    }

    [Fact]
    public async Task GetDailyBarsAsync_ShouldPassTheCancellationThrough_WhenTheCallerCancels()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        A.CallTo(() => _data.GetStockBarsAsync(A<string>._, A<string>._, A<string>._, A<string>._, A<string>._, A<string>._,
            A<int>._, A<string?>._, A<CancellationToken>._)).ThrowsAsync(new OperationCanceledException(cancelled.Token));

        var act = () => CreateProvider().GetDailyBarsAsync(Acme, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 4),
            cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // --- option chain ---

    private void ArrangeChain(Dictionary<string, AlpacaOptionSnapshot> snapshots, params AlpacaOptionContract[] contracts)
    {
        A.CallTo(() => _data.GetOptionChainAsync("ACME", "indicative", "2027-01-08", 1000, A<string?>._, A<CancellationToken>._))
            .Returns(new AlpacaOptionChainResponse(snapshots, null));
        A.CallTo(() => _reference.GetOptionContractsAsync("ACME", "2027-01-08", null, null, null, 10000, A<string?>._, A<CancellationToken>._))
            .Returns(new AlpacaOptionContractsResponse([.. contracts], null));
    }

    [Fact]
    public async Task GetOptionChainAsync_ShouldMergeTheSnapshotWithItsOpenInterest_WhenBothSourcesListTheContract()
    {
        var quoteTime = Now.AddMinutes(-16);
        ArrangeChain(
            new()
            {
                ["ACME270108P00095000"] = new AlpacaOptionSnapshot(new AlpacaQuote(quoteTime, 1.10m, 1.20m),
                    new AlpacaTrade(Now.AddMinutes(-30), 1.15m), Bar("2026-11-27T05:00:00Z", 1.15m, 37),
                    new AlpacaGreeks(-0.2512m), 0.3141m),
            },
            new AlpacaOptionContract("ACME270108P00095000", 812, new DateOnly(2026, 11, 26)));

        var entry = (await CreateProvider().GetOptionChainAsync(Acme, Expiry, CancellationToken.None)).Should().ContainSingle().Subject;

        entry.Should().Be(new OptionChainEntry(OptionSymbol.Parse("ACME270108P00095000"), Acme, Expiry, OptionRight.Put, 95m,
            1.10m, 1.20m, 1.15m, Now.AddMinutes(-30), 37, 812, new DateOnly(2026, 11, 26), 0.3141m, -0.2512m,
            new Provenance("alpaca", Freshness.Delayed, quoteTime)));
    }

    [Fact]
    public async Task GetOptionChainAsync_ShouldLeaveEveryMissingFieldNull_WhenAContractHasNoQuoteTradeOrGreeks()
    {
        ArrangeChain(
            new() { ["ACME270108C00110000"] = new AlpacaOptionSnapshot(new AlpacaQuote(Now, 0m, 0.05m), null, null, null, null) },
            new AlpacaOptionContract("ACME270108C00110000", null, null),
            new AlpacaOptionContract("ACME270108C00120000", 3, new DateOnly(2026, 11, 26)));

        var chain = await CreateProvider().GetOptionChainAsync(Acme, Expiry, CancellationToken.None);

        chain.Should().HaveCount(2);
        chain[0].Should().BeEquivalentTo(new
        {
            Strike = 110m,
            Bid = (decimal?)null,
            Ask = (decimal?)0.05m,
            Last = (decimal?)null,
            Volume = (long?)null,
            OpenInterest = (long?)null,
            OpenInterestDate = (DateOnly?)null,
            ImpliedVolatility = (decimal?)null,
            Delta = (decimal?)null,
        });
        chain[1].Should().BeEquivalentTo(new { Strike = 120m, Bid = (decimal?)null, Ask = (decimal?)null, OpenInterest = (long?)3 });
        chain[1].Provenance.AsOf.Should().Be(Now);
    }

    [Fact]
    public async Task GetOptionChainAsync_ShouldDropTheLastTrade_WhenAlpacaReportsItAtAZeroPrice()
    {
        ArrangeChain(
            new()
            {
                ["ACME270108P00095000"] = new AlpacaOptionSnapshot(new AlpacaQuote(Now, 1.10m, 1.20m),
                    new AlpacaTrade(Now.AddMinutes(-30), 0m), null, null, null),
            },
            new AlpacaOptionContract("ACME270108P00095000", 812, new DateOnly(2026, 11, 26)));

        var entry = (await CreateProvider().GetOptionChainAsync(Acme, Expiry, CancellationToken.None)).Should().ContainSingle().Subject;

        entry.Last.Should().BeNull();
        entry.LastTradeAt.Should().BeNull();
        entry.Bid.Should().Be(1.10m);
    }

    [Fact]
    public async Task GetOptionChainAsync_ShouldDropTheOpenInterestDate_WhenAlpacaGivesADateButNoOpenInterest()
    {
        ArrangeChain([], new AlpacaOptionContract("ACME270108P00095000", null, new DateOnly(2026, 11, 26)));

        var entry = (await CreateProvider().GetOptionChainAsync(Acme, Expiry, CancellationToken.None)).Should().ContainSingle().Subject;

        entry.OpenInterest.Should().BeNull();
        entry.OpenInterestDate.Should().BeNull();
    }

    [Fact]
    public async Task GetOptionChainAsync_ShouldOrderByStrikeThenRight_WhenAlpacaReturnsThemUnordered()
    {
        ArrangeChain([],
            new AlpacaOptionContract("ACME270108P00100000", 1, null),
            new AlpacaOptionContract("ACME270108C00095000", 1, null),
            new AlpacaOptionContract("ACME270108C00100000", 1, null));

        var chain = await CreateProvider().GetOptionChainAsync(Acme, Expiry, CancellationToken.None);

        chain.Select(e => e.Symbol.Value).Should().Equal("ACME270108C00095000", "ACME270108C00100000", "ACME270108P00100000");
    }

    [Fact]
    public async Task GetOptionChainAsync_ShouldDropContractsOfAnotherExpiryOrMalformedSymbols_WhenAlpacaReturnsThem()
    {
        ArrangeChain(
            new() { ["not-an-occ-symbol"] = new AlpacaOptionSnapshot(null, null, null, null, null) },
            new AlpacaOptionContract("ACME270115P00100000", 1, null),
            new AlpacaOptionContract("ACME270108P00100000", 1, null));

        var chain = await CreateProvider().GetOptionChainAsync(Acme, Expiry, CancellationToken.None);

        chain.Should().ContainSingle().Which.Symbol.Value.Should().Be("ACME270108P00100000");
    }

    [Theory]
    [InlineData("indicative", Freshness.Delayed)]
    [InlineData("opra", Freshness.Live)]
    public async Task GetOptionChainAsync_ShouldLabelTheFeedsFreshness_WhenAnOptionFeedIsConfigured(string feed, Freshness freshness)
    {
        A.CallTo(() => _data.GetOptionChainAsync(A<string>._, A<string>._, A<string>._, A<int>._, A<string?>._, A<CancellationToken>._))
            .Returns(new AlpacaOptionChainResponse(new() { ["ACME270108P00100000"] = new AlpacaOptionSnapshot(null, null, null, null, null) }, null));
        A.CallTo(() => _reference.GetOptionContractsAsync(A<string>._, A<string?>._, A<string?>._, A<string?>._, A<string?>._, A<int>._, A<string?>._, A<CancellationToken>._))
            .Returns(new AlpacaOptionContractsResponse([], null));

        var chain = await CreateProvider(optionFeed: feed).GetOptionChainAsync(Acme, Expiry, CancellationToken.None);

        chain.Single().Provenance.Freshness.Should().Be(freshness);
        A.CallTo(() => _data.GetOptionChainAsync("ACME", feed, "2027-01-08", 1000, null, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    // --- option contracts ---

    private void ArrangeContracts(string status, params string[] symbols) =>
        A.CallTo(() => _reference.GetOptionContractsAsync("ACME", null, "2024-02-02", "2024-03-15", status, 10000,
                A<string?>._, A<CancellationToken>._))
            .Returns(new AlpacaOptionContractsResponse([.. symbols.Select(s => new AlpacaOptionContract(s, null, null))], null));

    [Fact]
    public async Task GetOptionContractsAsync_ShouldListExpiredAndActiveContractsOnce_WhenBothStatusesListThem()
    {
        ArrangeContracts("active", "ACME240315P00095000", "ACME240315C00095000");
        ArrangeContracts("inactive", "ACME240202P00100000", "ACME240202P00095000", "ACME240315P00095000");

        var contracts = await CreateProvider().GetOptionContractsAsync(Acme, new DateOnly(2024, 2, 2), new DateOnly(2024, 3, 15),
            CancellationToken.None);

        contracts.Select(c => c.Symbol.Value).Should().Equal(
            "ACME240202P00095000", "ACME240202P00100000", "ACME240315C00095000", "ACME240315P00095000");
        contracts[0].Should().Be(new OptionContract(OptionSymbol.Parse("ACME240202P00095000"), Acme, new DateOnly(2024, 2, 2),
            OptionRight.Put, 95m, new Provenance("alpaca", Freshness.Delayed, Now)));
    }

    [Fact]
    public async Task GetOptionContractsAsync_ShouldLeaveOutAdjustedAndUnreadableSymbols_WhenAlpacaListsThem()
    {
        ArrangeContracts("active");
        ArrangeContracts("inactive", "ACME1240202P00095000", "NOT-A-SYMBOL", "ACME240202P00095000", "ACME240216P00095000");

        var contracts = await CreateProvider().GetOptionContractsAsync(Acme, new DateOnly(2024, 2, 2), new DateOnly(2024, 3, 15),
            CancellationToken.None);

        contracts.Select(c => c.Symbol.Value).Should().Equal("ACME240202P00095000", "ACME240216P00095000");
    }

    [Fact]
    public async Task GetOptionContractsAsync_ShouldThrowArgumentException_WhenTheRangeIsReversed()
    {
        var act = () => CreateProvider().GetOptionContractsAsync(Acme, new DateOnly(2024, 3, 15), new DateOnly(2024, 2, 2),
            CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    // --- option bars ---

    [Fact]
    public async Task GetOptionBarsAsync_ShouldReturnTheContractsBarsInDateOrder_WhenAlpacaReturnsThem()
    {
        var contract = OptionSymbol.Parse("ACME270108P00095000");
        A.CallTo(() => _data.GetOptionBarsAsync("ACME270108P00095000", "1Day", "2026-11-02", "2026-11-04", 10000, null, A<CancellationToken>._))
            .Returns(new AlpacaOptionBarsResponse(new()
            {
                ["ACME270108P00095000"] = [Bar("2026-11-04T05:00:00Z", 2.5m, 12), Bar("2026-11-02T05:00:00Z", 2.1m, 4)],
            }, null));

        var bars = await CreateProvider().GetOptionBarsAsync(contract, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 4),
            CancellationToken.None);

        bars.Select(b => (b.Date, b.Close, b.Volume)).Should().Equal((new DateOnly(2026, 11, 2), 2.1m, 4L), (new DateOnly(2026, 11, 4), 2.5m, 12L));
        bars.Should().OnlyContain(b => b.Symbol == contract && b.Provenance.Freshness == Freshness.Delayed);
    }

    [Fact]
    public async Task GetOptionBarsAsync_ShouldReturnEmpty_WhenAlpacaHasNoBarsForTheContract()
    {
        A.CallTo(() => _data.GetOptionBarsAsync(A<string>._, A<string>._, A<string>._, A<string>._, A<int>._, A<string?>._, A<CancellationToken>._))
            .Returns(new AlpacaOptionBarsResponse(null, null));

        var bars = await CreateProvider().GetOptionBarsAsync(OptionSymbol.Parse("ACME270108P00095000"),
            new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 4), CancellationToken.None);

        bars.Should().BeEmpty();
    }

    // --- corporate actions ---

    [Fact]
    public async Task GetCorporateActionsAsync_ShouldMapDividendsAndBothKindsOfSplitInRange_WhenAlpacaReturnsThem()
    {
        A.CallTo(() => _data.GetCorporateActionsAsync("ACME", "cash_dividend,forward_split,reverse_split", "2026-01-01",
                "2026-08-30", 1000, null, A<CancellationToken>._))
            .Returns(new AlpacaCorporateActionsResponse(new AlpacaCorporateActions(
                [
                    new AlpacaCashDividend("ACME", new DateOnly(2026, 5, 14), new DateOnly(2026, 5, 28), 0.42m, false),
                    new AlpacaCashDividend("ACME", new DateOnly(2026, 2, 12), null, 0.40m, true),
                    new AlpacaCashDividend("ACME", new DateOnly(2026, 7, 20), new DateOnly(2026, 8, 3), 0.43m, false),
                ],
                [new AlpacaSplit("ACME", new DateOnly(2026, 3, 2), 1m, 2m)],
                [new AlpacaSplit("ACME", new DateOnly(2026, 6, 1), 10m, 1m)]), null));

        var actions = await CreateProvider().GetCorporateActionsAsync(Acme, new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 30),
            CancellationToken.None);

        actions.Dividends.Select(d => (d.ExDate, d.CashPerShare, d.Special)).Should().Equal(
            (new DateOnly(2026, 2, 12), 0.40m, true), (new DateOnly(2026, 5, 14), 0.42m, false));
        actions.Splits.Select(s => (s.ExDate, s.OldRate, s.NewRate)).Should().Equal(
            (new DateOnly(2026, 3, 2), 1m, 2m), (new DateOnly(2026, 6, 1), 10m, 1m));
        actions.Dividends.Should().OnlyContain(d => d.Provenance == new Provenance("alpaca", Freshness.Delayed, Now));
    }

    // --- the calendar (FR-4, D-29) ---

    [Fact]
    public async Task GetMarketCalendarAsync_ShouldMapEachSessionsOpenAndClose_WhenAlpacaListsAnEarlyClose()
    {
        A.CallTo(() => _reference.GetCalendarAsync(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns([
                new AlpacaCalendarDay(new DateOnly(2026, 11, 27), "09:30", "13:00"),
                new AlpacaCalendarDay(new DateOnly(2026, 11, 25), "09:30", "16:00"),
            ]);

        var sessions = await CreateProvider().GetMarketCalendarAsync(new DateOnly(2026, 11, 25), new DateOnly(2026, 11, 27),
            CancellationToken.None);

        sessions.Should().Equal(
            new MarketSession(new DateOnly(2026, 11, 25), new TimeOnly(9, 30), new TimeOnly(16, 0), new Provenance("alpaca", Freshness.Live, Now)),
            new MarketSession(new DateOnly(2026, 11, 27), new TimeOnly(9, 30), new TimeOnly(13, 0), new Provenance("alpaca", Freshness.Live, Now)));
        A.CallTo(() => _reference.GetCalendarAsync("2026-11-25", "2026-11-27", A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task GetMarketCalendarAsync_ShouldLeaveOutDaysOutsideTheRange_WhenAlpacaListsThem()
    {
        A.CallTo(() => _reference.GetCalendarAsync(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns([
                new AlpacaCalendarDay(new DateOnly(2026, 11, 24), "09:30", "16:00"),
                new AlpacaCalendarDay(new DateOnly(2026, 11, 25), "09:30", "16:00"),
            ]);

        var sessions = await CreateProvider().GetMarketCalendarAsync(new DateOnly(2026, 11, 25), new DateOnly(2026, 11, 25),
            CancellationToken.None);

        sessions.Select(s => s.Date).Should().Equal(new DateOnly(2026, 11, 25));
    }

    [Theory]
    [InlineData("9.30", "16:00")]
    [InlineData("09:30", "")]
    [InlineData("16:00", "09:30")]
    public async Task GetMarketCalendarAsync_ShouldStopWithAnInvalidResponse_WhenASessionsTimesDoNotRead(string open, string close)
    {
        A.CallTo(() => _reference.GetCalendarAsync(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns([new AlpacaCalendarDay(new DateOnly(2026, 11, 25), open, close)]);

        var act = () => CreateProvider().GetMarketCalendarAsync(new DateOnly(2026, 11, 25), new DateOnly(2026, 11, 25),
            CancellationToken.None);

        (await act.Should().ThrowAsync<MarketDataException>()).Which.Kind.Should().Be(MarketDataErrorKind.InvalidResponse);
    }

    [Fact]
    public async Task GetMarketCalendarAsync_ShouldThrowArgumentException_WhenTheRangeIsReversed()
    {
        var act = () => CreateProvider().GetMarketCalendarAsync(new DateOnly(2026, 11, 25), new DateOnly(2026, 11, 24),
            CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        A.CallTo(() => _reference.GetCalendarAsync(A<string>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
    }
}
