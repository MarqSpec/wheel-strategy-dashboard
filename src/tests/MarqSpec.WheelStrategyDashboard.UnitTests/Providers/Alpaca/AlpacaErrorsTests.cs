using System.Net;
using System.Text.Json;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Alpaca;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Refit;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Providers.Alpaca;

// NFR-3: every vendor failure is a typed error; nothing from the request or the vendor's body leaks (NFR-2).
// Tested against the real Refit and Polly exception types the wrapper relies on (CONVENTIONS.md §3).
public class AlpacaErrorsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 18, 0, 0, TimeSpan.Zero);

    private static TimeProvider Clock()
    {
        var clock = A.Fake<TimeProvider>();
        A.CallTo(() => clock.GetUtcNow()).Returns(Now);
        return clock;
    }

    private static async Task<ApiException> ApiExceptionAsync(HttpStatusCode status, Action<HttpResponseMessage>? arrange = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "https://data.example.test/v2/stocks/ACME/snapshot");
        request.Headers.TryAddWithoutValidation(AlpacaAuthHandler.SecretKeyHeader, "synthetic-secret-0003");
        var response = new HttpResponseMessage(status)
        {
            RequestMessage = request,
            Content = new StringContent("""{"message":"vendor body synthetic-secret-0003"}"""),
        };
        arrange?.Invoke(response);
        return await ApiException.Create(request, HttpMethod.Get, response, new RefitSettings());
    }

    private static async Task<MarketDataException> MapAsync(Exception thrown, CancellationToken cancellationToken = default)
    {
        var act = () => AlpacaErrors.CallAsync<int>(_ => throw thrown, Clock(), cancellationToken);
        return (await act.Should().ThrowAsync<MarketDataException>()).Which;
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, MarketDataErrorKind.Authentication)]
    [InlineData(HttpStatusCode.Forbidden, MarketDataErrorKind.NotEntitled)]
    [InlineData(HttpStatusCode.TooManyRequests, MarketDataErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.BadRequest, MarketDataErrorKind.InvalidRequest)]
    [InlineData(HttpStatusCode.NotFound, MarketDataErrorKind.InvalidRequest)]
    [InlineData(HttpStatusCode.UnprocessableEntity, MarketDataErrorKind.InvalidRequest)]
    [InlineData(HttpStatusCode.InternalServerError, MarketDataErrorKind.Unavailable)]
    [InlineData(HttpStatusCode.BadGateway, MarketDataErrorKind.Unavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, MarketDataErrorKind.Unavailable)]
    [InlineData(HttpStatusCode.RequestTimeout, MarketDataErrorKind.Unavailable)]
    public async Task CallAsync_ShouldMapTheStatusToItsKind_WhenAlpacaAnswersWithAnError(HttpStatusCode status,
        MarketDataErrorKind kind)
    {
        var error = await MapAsync(await ApiExceptionAsync(status));

        error.Kind.Should().Be(kind);
        error.Message.Should().StartWith(kind + ":");
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task CallAsync_ShouldCarryNoSecretOrVendorBody_WhenItMapsAFailure(HttpStatusCode status)
    {
        var error = await MapAsync(await ApiExceptionAsync(status));

        error.Message.Should().NotContain("synthetic-secret-0003").And.NotContain("vendor body");
    }

    [Fact]
    public async Task CallAsync_ShouldTakeTheWaitFromRetryAfter_WhenTheRateLimitResponseNamesIt()
    {
        var error = await MapAsync(await ApiExceptionAsync(HttpStatusCode.TooManyRequests,
            r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7))));

        error.RetryAfter.Should().Be(TimeSpan.FromSeconds(7));
    }

    [Fact]
    public async Task CallAsync_ShouldTakeTheWaitFromTheRateLimitReset_WhenThereIsNoRetryAfter()
    {
        var error = await MapAsync(await ApiExceptionAsync(HttpStatusCode.TooManyRequests,
            r => r.Headers.TryAddWithoutValidation("X-RateLimit-Reset", Now.AddSeconds(42).ToUnixTimeSeconds().ToString(
                System.Globalization.CultureInfo.InvariantCulture))));

        error.RetryAfter.Should().Be(TimeSpan.FromSeconds(42));
    }

    [Fact]
    public async Task CallAsync_ShouldTakeTheWaitFromRetryAfter_WhenTheRateLimitResponseNamesADate()
    {
        var error = await MapAsync(await ApiExceptionAsync(HttpStatusCode.TooManyRequests,
            r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(Now.AddSeconds(9))));

        error.RetryAfter.Should().Be(TimeSpan.FromSeconds(9));
    }

    [Fact]
    public async Task CallAsync_ShouldWaitZeroNotANegativeTime_WhenTheRetryAfterDateHasPassed()
    {
        var error = await MapAsync(await ApiExceptionAsync(HttpStatusCode.TooManyRequests,
            r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(Now.AddSeconds(-30))));

        error.RetryAfter.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public async Task CallAsync_ShouldWaitZeroNotANegativeTime_WhenTheRateLimitResetHasPassed()
    {
        var error = await MapAsync(await ApiExceptionAsync(HttpStatusCode.TooManyRequests,
            r => r.Headers.TryAddWithoutValidation("X-RateLimit-Reset", Now.AddSeconds(-30).ToUnixTimeSeconds().ToString(
                System.Globalization.CultureInfo.InvariantCulture))));

        error.RetryAfter.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public async Task CallAsync_ShouldLeaveTheWaitUnknown_WhenTheRateLimitResponseNamesNone()
    {
        (await MapAsync(await ApiExceptionAsync(HttpStatusCode.TooManyRequests))).RetryAfter.Should().BeNull();
    }

    [Fact]
    public async Task CallAsync_ShouldMapToInvalidResponse_WhenThePayloadCannotBeRead()
    {
        (await MapAsync(new JsonException("bad"))).Kind.Should().Be(MarketDataErrorKind.InvalidResponse);
    }

    [Fact]
    public async Task CallAsync_ShouldMapToInvalidResponse_WhenRefitFailsToDeserialiseASuccess()
    {
        // Refit's own shape for a 200 whose body does not deserialise.
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://data.example.test/v2/assets");
        using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{not json") };
        var thrown = await ApiException.Create("An error occured deserializing the response.", request, HttpMethod.Get,
            response, new RefitSettings(), new JsonException("bad"));

        (await MapAsync(thrown)).Kind.Should().Be(MarketDataErrorKind.InvalidResponse);
    }

    [Fact]
    public async Task CallAsync_ShouldMapToUnavailable_WhenTheNetworkFails()
    {
        (await MapAsync(new HttpRequestException("refused"))).Kind.Should().Be(MarketDataErrorKind.Unavailable);
    }

    [Fact]
    public async Task CallAsync_ShouldMapToUnavailable_WhenTheResilienceTimeoutRejectsTheCall()
    {
        (await MapAsync(new TimeoutRejectedException())).Kind.Should().Be(MarketDataErrorKind.Unavailable);
    }

    [Fact]
    public async Task CallAsync_ShouldMapToUnavailable_WhenTheCircuitIsOpen()
    {
        (await MapAsync(new BrokenCircuitException())).Kind.Should().Be(MarketDataErrorKind.Unavailable);
    }

    [Fact]
    public async Task CallAsync_ShouldMapToUnavailable_WhenTheHttpClientTimesOutWithoutTheCallersToken()
    {
        (await MapAsync(new TaskCanceledException())).Kind.Should().Be(MarketDataErrorKind.Unavailable);
    }

    [Fact]
    public async Task CallAsync_ShouldRethrowTheCancellation_WhenTheCallerCancelled()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => AlpacaErrors.CallAsync<int>(ct => throw new OperationCanceledException(ct), Clock(), cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
