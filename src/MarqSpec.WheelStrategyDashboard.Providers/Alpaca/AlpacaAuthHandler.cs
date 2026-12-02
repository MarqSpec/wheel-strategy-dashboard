using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Providers.Alpaca;

/// <summary>
/// Attaches the Alpaca key and secret to every outbound call (CONVENTIONS.md §5), and refuses to send
/// when none is configured. The values never reach a log line, an exception message or a result.
/// </summary>
public sealed class AlpacaAuthHandler : DelegatingHandler
{
    public const string KeyIdHeader = "APCA-API-KEY-ID";
    public const string SecretKeyHeader = "APCA-API-SECRET-KEY";

    private readonly IOptions<AlpacaOptions> _options;

    public AlpacaAuthHandler(IOptions<AlpacaOptions> options) => _options = options;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var options = _options.Value;
        if (!options.HasCredentials)
        {
            throw new MarketDataException(MarketDataErrorKind.Authentication,
                "Authentication: no Alpaca key is configured; set Alpaca__KeyId and Alpaca__SecretKey.");
        }

        request.Headers.Remove(KeyIdHeader);
        request.Headers.Remove(SecretKeyHeader);
        request.Headers.TryAddWithoutValidation(KeyIdHeader, options.KeyId);
        request.Headers.TryAddWithoutValidation(SecretKeyHeader, options.SecretKey);
        return base.SendAsync(request, cancellationToken);
    }
}
