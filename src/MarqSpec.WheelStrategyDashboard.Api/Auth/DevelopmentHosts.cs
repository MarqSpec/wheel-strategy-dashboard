namespace MarqSpec.WheelStrategyDashboard.Api.Auth;

/// <summary>
/// Hosts Development accepts. Applied in code, not only from <c>appsettings.Development.json</c>: on Linux that
/// file is skipped when the environment name is not exactly <c>Development</c>, while
/// <see cref="Microsoft.Extensions.Hosting.HostEnvironmentEnvExtensions.IsDevelopment"/> is case-insensitive.
/// </summary>
public static class DevelopmentHosts
{
    /// <summary>
    /// Loopback, plus the names a Prometheus scraper in a container uses to reach the API: the compose service name
    /// <c>wheelstrategydashboard.api</c>, and <c>host.docker.internal</c> for an API run on the host. The host filter
    /// compares the host name, so the port is not listed.
    /// </summary>
    public const string Allowed =
        "localhost;127.0.0.1;[::1];wheelstrategydashboard.api;host.docker.internal";

    /// <summary>
    /// True when the list is missing, names no host once split on <c>;</c> and trimmed (<c>";"</c>,
    /// <c>"; ;"</c>), or contains <c>*</c>. In each case the host filter accepts every host: it falls back to
    /// <c>*</c> when the list has no entries.
    /// </summary>
    public static bool IsWildcard(string? allowedHosts)
    {
        if (string.IsNullOrWhiteSpace(allowedHosts))
        {
            return true;
        }

        var hosts = allowedHosts.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return hosts.Length == 0 || hosts.Any(host => host == "*");
    }

    /// <summary>
    /// The list the host filter is given: each entry trimmed and empty entries dropped, so <c>"localhost ;127.0.0.1"</c>
    /// becomes <c>"localhost;127.0.0.1"</c>. ASP.NET Core's host filter splits on <c>;</c> without trimming, so a
    /// padded entry would match no <c>Host</c>, while <see cref="IsWildcard"/> trims and counts it as a host. Null when
    /// the list is missing or names no entry: the caller then leaves the configured value as it is, because an empty
    /// list would make the filter answer every host.
    /// </summary>
    public static string? Trimmed(string? allowedHosts)
    {
        if (allowedHosts is null)
        {
            return null;
        }

        var hosts = allowedHosts.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return hosts.Length == 0 ? null : string.Join(';', hosts);
    }
}
