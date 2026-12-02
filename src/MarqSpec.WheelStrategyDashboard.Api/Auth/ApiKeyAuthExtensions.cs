using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.Auth;

/// <summary>Registers API-key authentication and the permission policies, and guards endpoints with them.</summary>
public static class ApiKeyAuthExtensions
{
    /// <summary>
    /// Binds <see cref="ApiKeyOptions"/> from the <c>ApiKeys</c> section and validates it at startup, registers the
    /// <c>X-Api-Key</c> scheme, one policy per permission (named by its wire name), and a fallback policy that
    /// requires a key on every endpoint that declares nothing (deny by default).
    /// </summary>
    public static IServiceCollection AddApiKeyAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ApiKeyOptions>()
            .Bind(configuration.GetSection(ApiKeyOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ApiKeyOptions>, ApiKeyOptionsValidator>();
        services.AddSingleton<ApiKeyStore>();

        services.AddAuthentication(ApiKeyAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
                ApiKeyAuthenticationHandler.SchemeName, configureOptions: null);

        var authorization = services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder(ApiKeyAuthenticationHandler.SchemeName)
                .RequireAuthenticatedUser()
                .Build());
        foreach (var permission in Enum.GetValues<ApiPermission>())
        {
            authorization.AddPolicy(permission.ToWireName(), policy => policy
                .AddAuthenticationSchemes(ApiKeyAuthenticationHandler.SchemeName)
                .RequireAuthenticatedUser()
                .RequireClaim(ApiKeyAuthenticationHandler.PermissionClaimType, permission.ToWireName()));
        }

        return services;
    }

    /// <summary>Requires a key holding <paramref name="permission"/>: 401 without a valid key, 403 without it.</summary>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, ApiPermission permission)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(permission.ToWireName());
}
