namespace MarqSpec.WheelStrategyDashboard.Providers;

/// <summary>Why a provider call failed (NFR-3).</summary>
public enum MarketDataErrorKind
{
    /// <summary>The vendor refused the configured credentials, or none are configured.</summary>
    Authentication,

    /// <summary>The credentials are valid but the subscription does not cover the data.</summary>
    NotEntitled,

    /// <summary>The vendor's rate limit was still exceeded after the retries.</summary>
    RateLimited,

    /// <summary>The vendor could not be reached or kept failing: timeouts, 5xx, an open circuit.</summary>
    Unavailable,

    /// <summary>The vendor answered with a payload that could not be read.</summary>
    InvalidResponse,

    /// <summary>The vendor refused the request's arguments.</summary>
    InvalidRequest,
}

/// <summary>
/// A typed provider failure. Its message names the category and what to do, and never carries a key, a secret,
/// a header or the vendor's response body (NFR-2).
/// </summary>
public sealed class MarketDataException : Exception
{
    public MarketDataException(MarketDataErrorKind kind, string message, TimeSpan? retryAfter = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
        RetryAfter = retryAfter;
    }

    public MarketDataException()
        : this(MarketDataErrorKind.Unavailable, "Unavailable: the market-data provider failed.")
    {
    }

    public MarketDataException(string message)
        : this(MarketDataErrorKind.Unavailable, message)
    {
    }

    public MarketDataException(string message, Exception innerException)
        : this(MarketDataErrorKind.Unavailable, message, innerException: innerException)
    {
    }

    public MarketDataErrorKind Kind { get; }

    /// <summary>For <see cref="MarketDataErrorKind.RateLimited"/>: how long the vendor asked to wait, when it said.</summary>
    public TimeSpan? RetryAfter { get; }
}
