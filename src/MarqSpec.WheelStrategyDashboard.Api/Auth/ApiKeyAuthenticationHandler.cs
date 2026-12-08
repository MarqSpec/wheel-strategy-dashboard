using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.Auth;

/// <summary>
/// Authenticates the <c>X-Api-Key</c> header against <see cref="ApiKeyStore"/> (D-15, D-18). No header is no
/// result when a key is configured (401). When none is configured, no header is a local caller holding every
/// permission, in every environment. That choice is the configuration, never a request header. An unknown key,
/// or the header sent twice, fails (401) either way. A missing and an unknown key get the same response when a
/// key is configured, and no response, failure message or claim carries the key (NFR-1, NFR-2).
/// </summary>
public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ApiKeyStore store,
    IOptions<ApiKeyOptions> keyOptions) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    /// <summary>The authentication scheme's name.</summary>
    public const string SchemeName = "ApiKey";

    /// <summary>The request header a caller presents its key in.</summary>
    public const string HeaderName = "X-Api-Key";

    /// <summary>The claim type each held permission is carried as, valued with its wire name.</summary>
    public const string PermissionClaimType = "permission";

    /// <inheritdoc />
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var values = Request.Headers[HeaderName];
        if (values.Count == 0 || (values.Count == 1 && string.IsNullOrEmpty(values[0])))
        {
            return Task.FromResult(ApiKeyOptions.KeyIsRequired(keyOptions.Value)
                ? AuthenticateResult.NoResult()
                : AuthenticateResult.Success(LocalTicket()));
        }

        if (values.Count > 1)
        {
            return Task.FromResult(AuthenticateResult.Fail("More than one API key header."));
        }

        var identity = store.Find(values[0]);
        if (identity is null)
        {
            return Task.FromResult(AuthenticateResult.Fail("Unknown API key."));
        }

        var claims = new List<Claim> { new(ClaimTypes.Name, identity.Name) };
        claims.AddRange(identity.Permissions.Select(p => new Claim(PermissionClaimType, p.ToWireName())));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }

    // A caller presents no key because none is configured. The name is not a secret; the claims are every
    // permission REQUIREMENTS.md §2 defines.
    private static AuthenticationTicket LocalTicket()
    {
        var claims = new List<Claim> { new(ClaimTypes.Name, "local") };
        claims.AddRange(Enum.GetValues<ApiPermission>().Select(p => new Claim(PermissionClaimType, p.ToWireName())));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return new AuthenticationTicket(principal, SchemeName);
    }

    /// <inheritdoc />
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = SchemeName;
        return TypedResults.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Unauthorized",
                detail: $"Unauthorized: present a valid API key in the {HeaderName} header.")
            .ExecuteAsync(Context);
    }

    /// <inheritdoc />
    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Forbidden",
                detail: "Forbidden: this API key does not hold the permission this route requires.")
            .ExecuteAsync(Context);
}
