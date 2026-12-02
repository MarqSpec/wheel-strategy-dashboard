using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Refit;

namespace MarqSpec.WheelStrategyDashboard.Providers.Alpaca;

/// <summary>
/// The one place a Refit or resilience-pipeline failure becomes a typed <see cref="MarketDataException"/>
/// (NFR-3). The vendor's body and the request's headers are never copied into the message (NFR-2).
/// </summary>
internal static class AlpacaErrors
{
    /// <summary>Runs one vendor call and maps its failure; cancellation by the caller passes through.</summary>
    public static async Task<T> CallAsync<T>(Func<CancellationToken, Task<T>> call, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        try
        {
            return await call(cancellationToken).ConfigureAwait(false);
        }
        catch (ApiException ex)
        {
            throw FromApiException(ex, clock);
        }
        catch (JsonException ex)
        {
            throw InvalidResponse(ex);
        }
        catch (HttpRequestException ex)
        {
            throw Unavailable("Alpaca could not be reached", ex);
        }
        catch (TimeoutRejectedException ex)
        {
            throw Unavailable("Alpaca did not answer in time", ex);
        }
        catch (BrokenCircuitException ex)
        {
            throw Unavailable("Alpaca has been failing and calls are paused", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw Unavailable("Alpaca did not answer in time", ex);
        }
    }

    public static MarketDataException FromApiException(ApiException exception, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception.IsSuccessStatusCode())
        {
            return InvalidResponse(exception);
        }

        return exception.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new MarketDataException(MarketDataErrorKind.Authentication,
                "Authentication: Alpaca refused the configured key; check Alpaca__KeyId, Alpaca__SecretKey and " +
                "that Alpaca__TradingBaseUrl matches the key's account.", innerException: exception),
            HttpStatusCode.Forbidden => new MarketDataException(MarketDataErrorKind.NotEntitled,
                "NotEntitled: the Alpaca subscription does not cover this data; check the configured feeds.",
                innerException: exception),
            HttpStatusCode.TooManyRequests => new MarketDataException(MarketDataErrorKind.RateLimited,
                "RateLimited: Alpaca's rate limit is exhausted; retry later.", RetryAfter(exception.Headers, clock),
                exception),
            HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity =>
                new MarketDataException(MarketDataErrorKind.InvalidRequest,
                    "InvalidRequest: Alpaca refused the request's arguments.", innerException: exception),
            _ => Unavailable("Alpaca failed", exception),
        };
    }

    private static MarketDataException InvalidResponse(Exception inner) =>
        new(MarketDataErrorKind.InvalidResponse, "InvalidResponse: Alpaca's answer could not be read.",
            innerException: inner);

    private static MarketDataException Unavailable(string what, Exception inner) =>
        new(MarketDataErrorKind.Unavailable, $"Unavailable: {what}; retry later.", innerException: inner);

    private static bool IsSuccessStatusCode(this ApiException exception) =>
        (int)exception.StatusCode is >= 200 and < 300;

    private static TimeSpan? RetryAfter(HttpResponseHeaders headers, TimeProvider clock)
    {
        if (headers.RetryAfter is { } retryAfter)
        {
            return retryAfter.Delta ?? NotNegative(retryAfter.Date - clock.GetUtcNow());
        }

        if (headers.TryGetValues("X-RateLimit-Reset", out var values)
            && long.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var epoch))
        {
            return NotNegative(DateTimeOffset.FromUnixTimeSeconds(epoch) - clock.GetUtcNow());
        }

        return null;
    }

    // A reset time already past means "now", never a negative wait.
    private static TimeSpan? NotNegative(TimeSpan? wait) => wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
}
