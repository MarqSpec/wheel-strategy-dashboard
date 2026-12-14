using MarqSpec.WheelStrategyDashboard.Api.Auth;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Auth;

// With no configured key the API serves without one (D-18). A configured key is still checked, and no failure
// message may carry a key (NFR-2).
public class ApiKeyOptionsValidatorTests
{
    private static readonly string OwnerKey = SyntheticKeys.Of("owner-key", "abcdef0123");
    private static readonly string ReaderKey = SyntheticKeys.Of("reader-key", "abcdef012");

    private static readonly ApiKeyOptionsValidator Sut = new();

    // key: null means OwnerKey, which is built at run time and so cannot be the default itself.
    private static ApiKeyEntry Entry(string name = "owner", string? key = null, string? group = null,
        params string[] permissions) =>
        new() { Name = name, Key = key ?? OwnerKey, Group = group, Permissions = [.. permissions] };

    private static ApiKeyOptions Options(params ApiKeyEntry[] keys) => new() { Keys = [.. keys] };

    [Fact]
    public void Validate_ShouldSucceed_WhenOneKeyHoldsAPermission()
    {
        var result = Sut.Validate(null, Options(Entry(permissions: "scanner:read")));

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Validate_ShouldSucceed_WhenTheKeyIsIssuedFromAGroup()
    {
        var result = Sut.Validate(null, Options(Entry(group: "Owner")));

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Validate_ShouldSucceed_WhenNoKeyIsConfigured()
    {
        var result = Sut.Validate(null, Options());

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Validate_ShouldSucceed_WhenTheOnlyEntryIsAnEmptyComposeSlot()
    {
        var result = Sut.Validate(null, Options(new ApiKeyEntry()));

        result.Succeeded.Should().BeTrue();
    }

    // compose.yaml's metrics slot, with WHEEL_API_KEY set and WHEEL_METRICS_KEY empty, binds a second entry whose
    // name and key are empty and whose one permission is an empty string. It must be skipped, not refused.
    [Fact]
    public void Validate_ShouldSucceed_WhenAnEmptyComposeSlotWithABlankPermissionSitsBesideAnOwnerKey()
    {
        var options = Options(
            Entry(group: "Owner"),
            new ApiKeyEntry { Name = "", Key = "", Permissions = [""] });

        var result = Sut.Validate(null, options);

        result.Succeeded.Should().BeTrue();
        options.ConfiguredKeys().Should().ContainSingle().Which.Name.Should().Be("owner");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_ShouldFail_WhenTheKeyIsBlank(string key)
    {
        var result = Sut.Validate(null, Options(Entry(key: key, permissions: "scanner:read")));

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("'owner'").And.Contain("has no key");
    }

    [Fact]
    public void Validate_ShouldFail_WhenTheKeyIsOneCharacterShorterThanTheMinimum()
    {
        var shortKey = new string('k', ApiKeyOptionsValidator.MinimumKeyLength - 1);

        var result = Sut.Validate(null, Options(Entry(key: shortKey, permissions: "scanner:read")));

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain($"at least {ApiKeyOptionsValidator.MinimumKeyLength} characters");
    }

    [Fact]
    public void Validate_ShouldSucceed_WhenTheKeyIsExactlyTheMinimumLength()
    {
        var key = new string('k', ApiKeyOptionsValidator.MinimumKeyLength);

        var result = Sut.Validate(null, Options(Entry(key: key, permissions: "scanner:read")));

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Validate_ShouldFail_WhenTheKeyIsPaddedWithWhitespace()
    {
        var result = Sut.Validate(null, Options(Entry(key: $" {OwnerKey}", permissions: "scanner:read")));

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("whitespace");
    }

    [Fact]
    public void Validate_ShouldFail_WhenAKeyHasNoName()
    {
        var result = Sut.Validate(null, Options(Entry(name: " ", permissions: "scanner:read")));

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("ApiKeys:Keys:0").And.Contain("has no name");
    }

    [Fact]
    public void Validate_ShouldFail_WhenTwoKeysShareAName()
    {
        var result = Sut.Validate(null, Options(
            Entry(permissions: "scanner:read"),
            Entry(key: ReaderKey, permissions: "scanner:read")));

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("'owner'").And.Contain("more than once");
    }

    [Fact]
    public void Validate_ShouldFail_WhenTwoEntriesShareAKey()
    {
        var result = Sut.Validate(null, Options(
            Entry(name: "owner", permissions: "scanner:read"),
            Entry(name: "reader", permissions: "history:read")));

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("'reader'").And.Contain("same key as");
    }

    [Fact]
    public void Validate_ShouldFail_WhenAPermissionIsUnknown()
    {
        var result = Sut.Validate(null, Options(Entry(permissions: ["scanner:read", "orders:write"])));

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("'owner'").And.Contain("unknown permission at index 1");
    }

    [Fact]
    public void Validate_ShouldFail_WhenTheGroupIsUnknown()
    {
        var result = Sut.Validate(null, Options(Entry(group: "Admin")));

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("'owner'").And.Contain("unknown group");
    }

    [Fact]
    public void Validate_ShouldFail_WhenTheKeyHoldsNoPermission()
    {
        var result = Sut.Validate(null, Options(Entry()));

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("'owner'").And.Contain("holds no permission");
    }

    // NFR-2: a startup failure is printed, so it must never echo a key, even one put in the wrong field.
    [Fact]
    public void Validate_ShouldNotEchoAnyConfiguredValue_WhenEveryRuleFails()
    {
        var shortKey = SyntheticKeys.Named("short-key");
        var keyInPermissionField = SyntheticKeys.Of("key-in-permission-field", "");
        var keyInGroupField = SyntheticKeys.Of("key-in-group-field", "abcd");

        var result = Sut.Validate(null, Options(
            Entry(name: "a", key: shortKey, permissions: keyInPermissionField),
            Entry(name: "b", key: OwnerKey, group: keyInGroupField),
            Entry(name: "c", key: OwnerKey, permissions: "scanner:read")));

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().NotContain(shortKey)
            .And.NotContain(keyInPermissionField)
            .And.NotContain(keyInGroupField)
            .And.NotContain(OwnerKey);
    }
}
