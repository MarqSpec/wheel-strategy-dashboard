using MarqSpec.WheelStrategyDashboard.Api.Cors;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.Auth;

// A keyless API accepts a request with no key (D-18), in any environment. A browser form on another origin can
// POST without a preflight, so a write in that mode needs the header the dashboard sends, and an Origin that is
// present must be one the CORS policy allows.
/// <summary>
/// While no API key is configured, refuses an unsafe method that a page on another origin could send without a
/// preflight.
/// </summary>
public sealed class KeylessWriteGuard(IOptions<ApiKeyOptions> keys, IOptions<DashboardCorsOptions> cors) : IMiddleware
{
    private static readonly HashSet<string> UnsafeMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "POST", "PUT", "PATCH", "DELETE",
    };

    /// <inheritdoc />
    public Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (ApiKeyOptions.KeyIsRequired(keys.Value) || !UnsafeMethods.Contains(context.Request.Method))
        {
            return next(context);
        }

        var correlation = context.Request.Headers["X-Correlation-Id"];
        if (correlation.Count != 1 || string.IsNullOrWhiteSpace(correlation.ToString()))
        {
            return Refuse(context, "Forbidden: a keyless write needs the X-Correlation-Id header.");
        }

        var origin = context.Request.Headers.Origin.ToString();
        if (origin.Length > 0
            && !cors.Value.AllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
        {
            return Refuse(context, "Forbidden: this origin may not write while the API is not requiring a key.");
        }

        return next(context);
    }

    /// <summary>
    /// Logs that the API is not requiring a key, and names the environment in force.
    /// Outside Development the line is Critical, says the API is OPEN, and says that anyone who can reach its address
    /// can call every route, because <c>AllowedHosts</c> only stops DNS rebinding.
    /// <c>DOTNET_ENVIRONMENT</c> names that environment when both it and <c>ASPNETCORE_ENVIRONMENT</c> are set.
    /// </summary>
    public static void LogKeyless(ILogger logger, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (environment.IsDevelopment())
        {
            KeylessDevelopment(logger, environment.EnvironmentName, null);
        }
        else
        {
            KeylessOpen(logger, environment.EnvironmentName, null);
        }
    }

    private static readonly Action<ILogger, string, Exception?> KeylessDevelopment = LoggerMessage.Define<string>(
        LogLevel.Warning,
        new EventId(1, nameof(LogKeyless)),
        "The API is not requiring an API key in environment {Environment} because none is configured. DOTNET_ENVIRONMENT names the environment when both it and ASPNETCORE_ENVIRONMENT are set.");

    private static readonly Action<ILogger, string, Exception?> KeylessOpen = LoggerMessage.Define<string>(
        LogLevel.Critical,
        new EventId(2, nameof(LogKeyless)),
        "OPEN: the API is not requiring an API key in environment {Environment}. Anyone who can reach this address can call every route; AllowedHosts only stops DNS rebinding. DOTNET_ENVIRONMENT names the environment when both it and ASPNETCORE_ENVIRONMENT are set.");

    private static Task Refuse(HttpContext context, string detail) =>
        Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Forbidden", detail: detail)
            .ExecuteAsync(context);
}
