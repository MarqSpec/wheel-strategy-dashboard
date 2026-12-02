namespace MarqSpec.WheelStrategyDashboard.Api.Cors;

/// <summary>
/// The browser origins allowed to call the API (ARCHITECTURE.md D-16), bound from the <c>Cors</c> section, e.g.
/// <c>Cors__AllowedOrigins__0=http://127.0.0.1:5173</c>. None by default: with nothing set, no browser page on
/// another origin can read an answer.
/// </summary>
public sealed class DashboardCorsOptions
{
    public const string SectionName = "Cors";

    /// <summary>Each an exact origin: scheme, host and port, no path and no trailing slash.</summary>
    public IList<string> AllowedOrigins { get; init; } = [];
}
