using System.Security.Claims;
using System.Text.Encodings.Web;
using MarqSpec.WheelStrategyDashboard.Api.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Auth;

public class ApiKeyAuthenticationHandlerTests
{
    private static readonly string ReaderKey = SyntheticKeys.Of("reader-key", "abcdef012");
    private static readonly string UnknownKey = SyntheticKeys.Of("unknown-key", "abcdef01");

    private static async Task<AuthenticateResult> AuthenticateAsync(params string[] headerValues)
    {
        var schemeOptions = A.Fake<IOptionsMonitor<AuthenticationSchemeOptions>>();
        A.CallTo(() => schemeOptions.Get(A<string>._)).Returns(new AuthenticationSchemeOptions());
        var configured = new ApiKeyOptions
        {
            Keys = [new ApiKeyEntry { Name = "reader", Key = ReaderKey, Permissions = ["scanner:read", "history:read"] }],
        };
        var keyOptions = A.Fake<IOptions<ApiKeyOptions>>();
        A.CallTo(() => keyOptions.Value).Returns(configured);
        var sut = new ApiKeyAuthenticationHandler(
            schemeOptions, NullLoggerFactory.Instance, UrlEncoder.Default, new ApiKeyStore(keyOptions), keyOptions);

        var context = new DefaultHttpContext();
        if (headerValues.Length > 0)
        {
            context.Request.Headers[ApiKeyAuthenticationHandler.HeaderName] = headerValues;
        }

        await sut.InitializeAsync(
            new AuthenticationScheme(ApiKeyAuthenticationHandler.SchemeName, null, typeof(ApiKeyAuthenticationHandler)),
            context);
        return await sut.AuthenticateAsync();
    }

    [Fact]
    public async Task AuthenticateAsync_ShouldReturnNoResult_WhenNoKeyIsPresented()
    {
        var result = await AuthenticateAsync();

        result.None.Should().BeTrue();
    }

    [Fact]
    public async Task AuthenticateAsync_ShouldReturnNoResult_WhenTheHeaderIsEmpty()
    {
        var result = await AuthenticateAsync("");

        result.None.Should().BeTrue();
    }

    [Fact]
    public async Task AuthenticateAsync_ShouldFail_WhenTheKeyIsUnknown()
    {
        var result = await AuthenticateAsync(UnknownKey);

        result.Succeeded.Should().BeFalse();
        result.Failure.Should().NotBeNull();
    }

    // A second header value could smuggle a valid key past a proxy that inspects only the first.
    [Fact]
    public async Task AuthenticateAsync_ShouldFail_WhenTheHeaderIsSentTwice()
    {
        var result = await AuthenticateAsync(ReaderKey, ReaderKey);

        result.Succeeded.Should().BeFalse();
        result.Failure.Should().NotBeNull();
    }

    // NFR-2: the failure message is logged by the framework, so it must not carry the presented key.
    [Fact]
    public async Task AuthenticateAsync_ShouldNotEchoThePresentedKey_WhenTheKeyIsUnknown()
    {
        var result = await AuthenticateAsync(UnknownKey);

        result.Failure!.Message.Should().NotContain(UnknownKey);
    }

    [Fact]
    public async Task AuthenticateAsync_ShouldCarryExactlyTheKeysPermissions_WhenTheKeyMatches()
    {
        var result = await AuthenticateAsync(ReaderKey);

        result.Succeeded.Should().BeTrue();
        result.Principal!.FindAll(ApiKeyAuthenticationHandler.PermissionClaimType).Select(c => c.Value)
            .Should().BeEquivalentTo(["scanner:read", "history:read"]);
    }

    // NFR-2: the principal is what middleware may log, so it holds no key material, plain or hashed.
    [Fact]
    public async Task AuthenticateAsync_ShouldPutNoKeyMaterialInTheClaims_WhenTheKeyMatches()
    {
        var result = await AuthenticateAsync(ReaderKey);

        result.Principal!.Claims.Should().OnlyContain(c =>
            c.Type == ApiKeyAuthenticationHandler.PermissionClaimType || c.Type == ClaimTypes.Name);
        result.Principal.Claims.Select(c => c.Value).Should().NotContain(v => v.Contains(ReaderKey));
    }

    [Fact]
    public async Task AuthenticateAsync_ShouldReturnNoResult_WhenAClientHeaderClaimsTheCallIsLocal()
    {
        var schemeOptions = A.Fake<IOptionsMonitor<AuthenticationSchemeOptions>>();
        A.CallTo(() => schemeOptions.Get(A<string>._)).Returns(new AuthenticationSchemeOptions());
        var configured = new ApiKeyOptions
        {
            Keys = [new ApiKeyEntry { Name = "reader", Key = ReaderKey, Permissions = ["scanner:read"] }],
        };
        var keyOptions = A.Fake<IOptions<ApiKeyOptions>>();
        A.CallTo(() => keyOptions.Value).Returns(configured);
        var sut = new ApiKeyAuthenticationHandler(
            schemeOptions, NullLoggerFactory.Instance, UrlEncoder.Default, new ApiKeyStore(keyOptions), keyOptions);
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Local"] = "true";
        context.Request.Headers["X-Forwarded-Host"] = "localhost";
        context.Request.Headers["X-Forwarded-For"] = "127.0.0.1";
        await sut.InitializeAsync(
            new AuthenticationScheme(ApiKeyAuthenticationHandler.SchemeName, null, typeof(ApiKeyAuthenticationHandler)),
            context);

        var claimed = await sut.AuthenticateAsync();

        claimed.None.Should().BeTrue();
    }
}
