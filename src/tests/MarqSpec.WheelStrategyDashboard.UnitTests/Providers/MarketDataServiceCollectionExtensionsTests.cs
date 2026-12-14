using System.Net;
using System.Text;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Alpaca;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Providers;

// The composition: which provider is the default (UC-5), that misconfiguration fails the start (§6), and that the
// real HTTP pipeline (auth handler, resilience, Refit, the JSON context, the client's logging) sends the key without
// ever logging it (NFR-2). The network is a FakeItEasy primary handler: nothing leaves the process, no file is read.
public sealed class MarketDataServiceCollectionExtensionsTests : IDisposable
{
    private static readonly string SyntheticKeyId = SyntheticKeys.AlpacaKeyId("KEYID0007");
    private static readonly string SyntheticSecret = SyntheticKeys.AlpacaSecret("never-real-0007");

    // RFC 2606 .invalid names never resolve: even a handler bypass could not reach Alpaca.
    private const string DataHost = "https://data.alpaca.invalid";
    private const string TradingHost = "https://paper-api.alpaca.invalid";

    private readonly List<HttpRequestMessage> _sent = [];
    private readonly List<TimeSpan> _sentAt = [];
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly List<string> _logged = [];
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();
    private ServiceProvider? _services;

    public void Dispose() => _services?.Dispose();

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    private static IConfiguration WithAlpacaKey(params (string Key, string Value)[] extra) =>
        Configuration([("Alpaca:KeyId", SyntheticKeyId), ("Alpaca:SecretKey", SyntheticSecret), ("Alpaca:RetryDelay", "00:00:00.001"),
            ("Alpaca:DataBaseUrl", DataHost), ("Alpaca:TradingBaseUrl", TradingHost), .. extra]);

    private ServiceProvider Build(IConfiguration configuration)
    {
        var loggerProvider = A.Fake<ILoggerProvider>();
        var logger = A.Fake<ILogger>();
        A.CallTo(() => logger.IsEnabled(A<LogLevel>._)).Returns(true);
        A.CallTo(logger).Where(call => call.Method.Name == nameof(ILogger.Log))
            .Invokes(call => _logged.Add(string.Join(" | ", call.Arguments.Select(a => a?.ToString()))));
        A.CallTo(() => loggerProvider.CreateLogger(A<string>._)).Returns(logger);

        var primary = A.Fake<HttpMessageHandler>();
        A.CallTo(primary).Where(call => call.Method.Name == "SendAsync")
            .WithReturnType<Task<HttpResponseMessage>>()
            .ReturnsLazily(call =>
            {
                var request = call.GetArgument<HttpRequestMessage>(0)!;
                _sent.Add(request);
                _sentAt.Add(_clock.Elapsed);
                var response = _responses.Count > 0 ? _responses.Dequeue()(request) : Json("{}");
                response.RequestMessage = request;
                return Task.FromResult(response);
            });

        var services = new ServiceCollection()
            .AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(loggerProvider))
            .AddMarketData(configuration);
        // Registered after AddMarketData so it replaces the primary handler Refit sets on each client: no socket opens.
        services.ConfigureAll<HttpClientFactoryOptions>(factory =>
            factory.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = primary));
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        return _services;
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task StartHostAsync(IConfiguration configuration)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddConfiguration(configuration);
        builder.Services.AddMarketData(builder.Configuration);
        using var host = builder.Build();
        await host.StartAsync();
        await host.StopAsync();
    }

    [Fact]
    public void AddMarketData_ShouldResolveTheSyntheticMarket_WhenNoAlpacaKeyIsConfigured()
    {
        Build(Configuration()).GetRequiredService<IMarketDataProvider>().Should().BeOfType<SyntheticMarketDataProvider>();
    }

    [Fact]
    public void AddMarketData_ShouldResolveAlpaca_WhenTheKeyAndSecretAreConfigured()
    {
        Build(WithAlpacaKey()).GetRequiredService<IMarketDataProvider>().Should().BeOfType<AlpacaMarketDataProvider>();
    }

    [Fact]
    public void AddMarketData_ShouldBindTheSeed_WhenTheSyntheticMarketIsConfigured()
    {
        Build(Configuration(("SyntheticMarket:Seed", "99")))
            .GetRequiredService<IOptions<SyntheticMarketOptions>>().Value.Seed.Should().Be(99);
    }

    [Fact]
    public async Task AddMarketData_ShouldStartTheHost_WhenNoAlpacaKeyIsConfigured()
    {
        var act = () => StartHostAsync(Configuration());

        await act.Should().NotThrowAsync();
    }

    public static TheoryData<string, string> InvalidAlpacaSettings => new()
    {
        { "Alpaca:KeyId", SyntheticKeyId },
        { "Alpaca:SecretKey", SyntheticSecret },
        { "Alpaca:DataBaseUrl", "http://data.alpaca.markets" },
        { "Alpaca:OptionFeed", "realtime" },
    };

    [Theory]
    [MemberData(nameof(InvalidAlpacaSettings))]
    public async Task AddMarketData_ShouldFailTheStartWithoutEchoingTheSecret_WhenTheAlpacaSettingsAreInvalid(string key,
        string value)
    {
        var act = () => StartHostAsync(Configuration((key, value)));

        var failure = (await act.Should().ThrowAsync<OptionsValidationException>()).Which;
        failure.Message.Should().NotContain(SyntheticKeyId).And.NotContain(SyntheticSecret);
    }

    [Fact]
    public async Task AddMarketData_ShouldSendTheKeyToTheDataHost_WhenAlpacaIsCalled()
    {
        _responses.Enqueue(_ => Json("""{"symbol":"ACME","latestQuote":{"t":"2026-11-27T17:59:58.123456789Z","bx":"V","bp":101.2,"bs":3,"ax":"V","ap":101.3,"as":2,"c":["R"],"z":"A"}}"""));
        var provider = Build(WithAlpacaKey()).GetRequiredService<IMarketDataProvider>();

        var quote = await provider.GetLatestStockQuoteAsync(Ticker.Parse("ACME"), CancellationToken.None);

        quote.Bid.Should().Be(101.2m);
        var request = _sent.Should().ContainSingle().Subject;
        request.RequestUri.Should().Be(new Uri(DataHost + "/v2/stocks/ACME/snapshot?feed=iex"));
        request.Method.Should().Be(HttpMethod.Get);
        request.Headers.GetValues(AlpacaAuthHandler.KeyIdHeader).Should().Equal(SyntheticKeyId);
        request.Headers.GetValues(AlpacaAuthHandler.SecretKeyHeader).Should().Equal(SyntheticSecret);
    }

    [Fact]
    public async Task AddMarketData_ShouldNeverLogTheKeyOrSecret_WhenTraceLoggingIsOnAndAlpacaRefusesThem()
    {
        _responses.Enqueue(_ => Json("""{"message":"forbidden"}""", HttpStatusCode.Unauthorized));
        var provider = Build(WithAlpacaKey()).GetRequiredService<IMarketDataProvider>();

        var act = () => provider.GetLatestStockQuoteAsync(Ticker.Parse("ACME"), CancellationToken.None);

        (await act.Should().ThrowAsync<MarketDataException>()).Which.Kind.Should().Be(MarketDataErrorKind.Authentication);
        _logged.Should().NotBeEmpty();
        _logged.Should().Contain(line => line.Contains(AlpacaAuthHandler.SecretKeyHeader));
        _logged.Should().NotContain(line => line.Contains(SyntheticKeyId) || line.Contains(SyntheticSecret));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task AddMarketData_ShouldNotRetry_WhenAlpacaRefusesTheKey(HttpStatusCode status)
    {
        _responses.Enqueue(_ => Json("{}", status));
        _responses.Enqueue(_ => Json("{}"));
        var provider = Build(WithAlpacaKey()).GetRequiredService<IMarketDataProvider>();

        var act = () => provider.GetLatestStockQuoteAsync(Ticker.Parse("ACME"), CancellationToken.None);

        await act.Should().ThrowAsync<MarketDataException>();
        _sent.Should().ContainSingle();
    }

    [Fact]
    public async Task AddMarketData_ShouldRetryAndSucceed_WhenAlpacaFailsTransiently()
    {
        _responses.Enqueue(_ => Json("{}", HttpStatusCode.ServiceUnavailable));
        _responses.Enqueue(_ => Json("{}", HttpStatusCode.TooManyRequests));
        _responses.Enqueue(_ => Json("""{"latestTrade":{"t":"2026-11-27T17:59:00Z","x":"V","p":101.25,"s":5,"c":["@"],"i":1,"z":"A"}}"""));
        var provider = Build(WithAlpacaKey()).GetRequiredService<IMarketDataProvider>();

        var quote = await provider.GetLatestStockQuoteAsync(Ticker.Parse("ACME"), CancellationToken.None);

        quote.Last.Should().Be(101.25m);
        _sent.Should().HaveCount(3);
    }

    [Fact]
    public async Task AddMarketData_ShouldWaitForRetryAfter_WhenAlpacaRateLimitsTheCall()
    {
        // RetryDelay is 1 ms here, so a gap of most of a second can only come from the header.
        var wait = TimeSpan.FromSeconds(1);
        _responses.Enqueue(_ =>
        {
            var limited = Json("{}", HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(wait);
            return limited;
        });
        _responses.Enqueue(_ => Json("""{"latestTrade":{"t":"2026-11-27T17:59:00Z","x":"V","p":101.25,"s":5,"c":["@"],"i":1,"z":"A"}}"""));
        var provider = Build(WithAlpacaKey()).GetRequiredService<IMarketDataProvider>();

        var quote = await provider.GetLatestStockQuoteAsync(Ticker.Parse("ACME"), CancellationToken.None);

        quote.Last.Should().Be(101.25m);
        _sentAt.Should().HaveCount(2);
        (_sentAt[1] - _sentAt[0]).Should().BeGreaterThanOrEqualTo(wait - TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task AddMarketData_ShouldDegradeToUnavailable_WhenTheRetriesAreExhausted()
    {
        for (var i = 0; i < 10; i++)
        {
            _responses.Enqueue(_ => Json("{}", HttpStatusCode.BadGateway));
        }

        var provider = Build(WithAlpacaKey()).GetRequiredService<IMarketDataProvider>();

        var act = () => provider.GetLatestStockQuoteAsync(Ticker.Parse("ACME"), CancellationToken.None);

        (await act.Should().ThrowAsync<MarketDataException>()).Which.Kind.Should().Be(MarketDataErrorKind.Unavailable);
        _sent.Should().HaveCount(4);
    }

    [Fact]
    public async Task AddMarketData_ShouldReadOpenInterestFromTheTradingHostsStrings_WhenTheChainIsMerged()
    {
        _responses.Enqueue(_ => Json("""
            {"snapshots":{"ACME270108P00095000":{"latestQuote":{"t":"2026-11-27T17:44:00Z","bx":"C","bp":1.1,"bs":4,"ax":"C","ap":1.2,"as":9,"c":"A"},
              "greeks":{"delta":-0.2512,"gamma":0.05,"rho":-0.01,"theta":-0.02,"vega":0.1},"impliedVolatility":0.3141}},
             "next_page_token":null}
            """));
        _responses.Enqueue(_ => Json("""
            {"option_contracts":[{"id":"00000000-0000-0000-0000-000000000001","symbol":"ACME270108P00095000","name":"ACME Jan 8 2027 95 Put",
              "status":"active","tradable":true,"expiration_date":"2027-01-08","root_symbol":"ACME","underlying_symbol":"ACME",
              "underlying_asset_id":"00000000-0000-0000-0000-000000000002","type":"put","style":"american","strike_price":"95",
              "multiplier":"100","size":"100","open_interest":"812","open_interest_date":"2026-11-26","close_price":"1.15",
              "close_price_date":"2026-11-26","ppind":true}],"next_page_token":null}
            """));
        var provider = Build(WithAlpacaKey()).GetRequiredService<IMarketDataProvider>();

        var chain = await provider.GetOptionChainAsync(Ticker.Parse("ACME"), new DateOnly(2027, 1, 8), CancellationToken.None);

        chain.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            Bid = (decimal?)1.1m,
            Ask = (decimal?)1.2m,
            OpenInterest = (long?)812,
            Delta = (decimal?)-0.2512m,
            ImpliedVolatility = (decimal?)0.3141m,
        });
        _sent.Select(r => r.RequestUri!.GetLeftPart(UriPartial.Path)).Should().Equal(
            DataHost + "/v1beta1/options/snapshots/ACME",
            TradingHost + "/v2/options/contracts");
    }
}
