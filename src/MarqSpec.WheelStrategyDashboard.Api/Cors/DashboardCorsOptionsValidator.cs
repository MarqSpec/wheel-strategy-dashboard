using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.Cors;

/// <summary>
/// Refuses an allowed origin that is not an exact http(s) scheme, host and port: a wildcard, a path or a trailing
/// slash would either open the API to every page or match nothing, and both fail silently in the browser.
/// </summary>
public sealed class DashboardCorsOptionsValidator : IValidateOptions<DashboardCorsOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, DashboardCorsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        for (var i = 0; i < options.AllowedOrigins.Count; i++)
        {
            if (!IsOrigin(options.AllowedOrigins[i]))
            {
                failures.Add(
                    $"Cors:AllowedOrigins:{i} is not an origin; give the scheme, host and port only, "
                    + "e.g. http://127.0.0.1:5173.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsOrigin(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && string.Equals(value, uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)
        && !value.EndsWith('/');
}
