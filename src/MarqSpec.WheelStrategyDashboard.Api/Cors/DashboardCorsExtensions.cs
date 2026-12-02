using MarqSpec.WheelStrategyDashboard.Api.Auth;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.Cors;

/// <summary>
/// The dashboard calls the API straight from the browser (ARCHITECTURE.md D-16), so the API answers CORS for the
/// configured origins: the reads and writes the tabs make, with the key and correlation headers they send.
/// </summary>
public static class DashboardCorsExtensions
{
    /// <summary>The CORS policy the pipeline applies to every endpoint.</summary>
    public const string PolicyName = "dashboard";

    /// <summary>Binds and validates <see cref="DashboardCorsOptions"/> at start-up and registers the policy.</summary>
    public static IServiceCollection AddDashboardCors(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<DashboardCorsOptions>()
            .Bind(configuration.GetSection(DashboardCorsOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<DashboardCorsOptions>, DashboardCorsOptionsValidator>();

        services.AddCors();
        services.AddOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>()
            .Configure<IOptions<DashboardCorsOptions>>((cors, dashboard) =>
                cors.AddPolicy(PolicyName, policy => policy
                    .WithOrigins([.. dashboard.Value.AllowedOrigins])
                    .WithMethods("GET", "POST", "PUT")
                    .WithHeaders(ApiKeyAuthenticationHandler.HeaderName, "Content-Type", "X-Correlation-Id")));
        return services;
    }

    /// <summary>
    /// Applies the policy. Runs before authentication, so a preflight, which carries no key, is answered rather than
    /// refused with 401.
    /// </summary>
    public static IApplicationBuilder UseDashboardCors(this IApplicationBuilder app) => app.UseCors(PolicyName);
}
