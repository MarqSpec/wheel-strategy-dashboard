using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Providers.Alpaca;

/// <summary>
/// The Alpaca connection, bound from the <c>Alpaca</c> configuration section. The key and secret come from the
/// environment (<c>Alpaca__KeyId</c>, <c>Alpaca__SecretKey</c>), never from a committed file, and are never
/// logged (CONVENTIONS.md §6, §11). With neither set, the synthetic market is used (UC-5).
/// </summary>
public sealed class AlpacaOptions
{
    public const string SectionName = "Alpaca";

    /// <summary>The API key id (<c>APCA-API-KEY-ID</c>). Secret.</summary>
    public string KeyId { get; set; } = string.Empty;

    /// <summary>The API secret (<c>APCA-API-SECRET-KEY</c>). Secret.</summary>
    public string SecretKey { get; set; } = string.Empty;

    /// <summary>The market-data host. Default <c>https://data.alpaca.markets</c>.</summary>
    public Uri DataBaseUrl { get; set; } = new("https://data.alpaca.markets");

    /// <summary>
    /// The host of the read-only reference endpoints (<c>/v2/assets</c>, <c>/v2/options/contracts</c>), which must
    /// match the account the key belongs to. Default the paper host, <c>https://paper-api.alpaca.markets</c>.
    /// </summary>
    public Uri TradingBaseUrl { get; set; } = new("https://paper-api.alpaca.markets");

    /// <summary>The stock feed: <c>iex</c> (default, free), <c>sip</c> or <c>delayed_sip</c>.</summary>
    public string StockFeed { get; set; } = "iex";

    /// <summary>The options feed: <c>indicative</c> (default, free, delayed) or <c>opra</c>.</summary>
    public string OptionFeed { get; set; } = "indicative";

    /// <summary>The timeout of one attempt of one call. Default 10 seconds, at most 120.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The base delay of the jittered exponential backoff between retries. Default 2 seconds, at most 30.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>True when both the key and the secret are configured.</summary>
    public bool HasCredentials => !string.IsNullOrWhiteSpace(KeyId) && !string.IsNullOrWhiteSpace(SecretKey);

    public override string ToString() =>
        $"AlpacaOptions {{ Credentials = {(HasCredentials ? "configured" : "none")}, DataBaseUrl = {DataBaseUrl}, " +
        $"TradingBaseUrl = {TradingBaseUrl}, StockFeed = {StockFeed}, OptionFeed = {OptionFeed} }}";
}

/// <summary>Validates <see cref="AlpacaOptions"/> at startup. Its messages name settings, never their values.</summary>
public sealed class AlpacaOptionsValidator : IValidateOptions<AlpacaOptions>
{
    internal static readonly string[] StockFeeds = ["iex", "sip", "delayed_sip"];
    internal static readonly string[] OptionFeeds = ["indicative", "opra"];

    public ValidateOptionsResult Validate(string? name, AlpacaOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.KeyId) != string.IsNullOrWhiteSpace(options.SecretKey))
        {
            failures.Add("Alpaca__KeyId and Alpaca__SecretKey are set together or not at all.");
        }

        if (!IsHttps(options.DataBaseUrl))
        {
            failures.Add("Alpaca__DataBaseUrl must be an absolute https URL.");
        }

        if (!IsHttps(options.TradingBaseUrl))
        {
            failures.Add("Alpaca__TradingBaseUrl must be an absolute https URL.");
        }

        if (!StockFeeds.Contains(options.StockFeed, StringComparer.Ordinal))
        {
            failures.Add("Alpaca__StockFeed must be one of iex, sip or delayed_sip.");
        }

        if (!OptionFeeds.Contains(options.OptionFeed, StringComparer.Ordinal))
        {
            failures.Add("Alpaca__OptionFeed must be one of indicative or opra.");
        }

        if (options.AttemptTimeout <= TimeSpan.Zero || options.AttemptTimeout > TimeSpan.FromSeconds(120))
        {
            failures.Add("Alpaca__AttemptTimeout must be more than 0 and at most 120 seconds.");
        }

        if (options.RetryDelay <= TimeSpan.Zero || options.RetryDelay > TimeSpan.FromSeconds(30))
        {
            failures.Add("Alpaca__RetryDelay must be more than 0 and at most 30 seconds.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsHttps(Uri? url) => url is { IsAbsoluteUri: true } && url.Scheme == Uri.UriSchemeHttps;
}
