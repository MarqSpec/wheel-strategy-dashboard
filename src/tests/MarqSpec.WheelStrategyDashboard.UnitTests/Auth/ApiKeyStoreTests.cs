using MarqSpec.WheelStrategyDashboard.Api.Auth;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Auth;

public class ApiKeyStoreTests
{
    private static readonly string OwnerKey = SyntheticKeys.Of("owner-key", "abcdef0123");
    private static readonly string ReaderKey = SyntheticKeys.Of("reader-key", "abcdef012");

    private static ApiKeyStore Store(params ApiKeyEntry[] keys)
    {
        var options = A.Fake<IOptions<ApiKeyOptions>>();
        A.CallTo(() => options.Value).Returns(new ApiKeyOptions { Keys = [.. keys] });
        return new ApiKeyStore(options);
    }

    private static ApiKeyStore TwoKeys() => Store(
        new ApiKeyEntry { Name = "owner", Key = OwnerKey, Group = "Owner" },
        new ApiKeyEntry { Name = "reader", Key = ReaderKey, Permissions = ["scanner:read"] });

    [Fact]
    public void Find_ShouldReturnTheKeysNameAndPermissions_WhenTheKeyMatches()
    {
        var identity = TwoKeys().Find(ReaderKey);

        identity.Should().NotBeNull();
        identity!.Name.Should().Be("reader");
        identity.Permissions.Should().BeEquivalentTo([ApiPermission.ScannerRead]);
    }

    // A blank slot compose leaves when no key is set is not a key: the store holds only the configured entries, so a
    // blank presented key matches nothing, whatever whitespace the slot held.
    [Theory]
    [InlineData(" ")]
    [InlineData("\t")]
    [InlineData("  ")]
    public void Find_ShouldMatchNoBlankSlot_WhenTheSlotOnlyHoldsWhitespace(string blank)
    {
        var store = Store(
            new ApiKeyEntry { Name = "owner", Key = OwnerKey, Group = "Owner" },
            new ApiKeyEntry { Name = " ", Key = blank, Permissions = [" "] });

        store.Find(blank).Should().BeNull();
        store.Find(OwnerKey)!.Name.Should().Be("owner");
    }

    [Fact]
    public void Find_ShouldExpandTheGroup_WhenTheKeyWasIssuedFromOne()
    {
        var identity = TwoKeys().Find(OwnerKey);

        identity!.Permissions.Should().BeEquivalentTo(Enum.GetValues<ApiPermission>());
    }

    [Fact]
    public void Find_ShouldUniteTheGroupAndTheListedPermissions_WhenTheKeyHasBoth()
    {
        var store = Store(new ApiKeyEntry
        {
            Name = "reader-plus",
            Key = ReaderKey,
            Group = "ReadOnly",
            Permissions = ["backtest:run"],
        });

        store.Find(ReaderKey)!.Permissions.Should().BeEquivalentTo(
        [
            ApiPermission.ScannerRead, ApiPermission.PositionsRead, ApiPermission.HistoryRead, ApiPermission.BacktestRead,
            ApiPermission.BacktestRun,
        ]);
    }

    // Absent, empty, unknown, the owner key in upper case, one character short, one too many, and with a leading space.
    public static TheoryData<string?> NotExactlyAConfiguredKey => new()
    {
        null,
        "",
        SyntheticKeys.Of("unknown-key", "abcdef01"),
        SyntheticKeys.Of("owner-key", "abcdef0123").ToUpperInvariant(),
        SyntheticKeys.Of("owner-key", "abcdef012"),
        SyntheticKeys.Of("owner-key", "abcdef01234"),
        " " + SyntheticKeys.Of("owner-key", "abcdef0123"),
    };

    [Theory]
    [MemberData(nameof(NotExactlyAConfiguredKey))]
    public void Find_ShouldReturnNull_WhenThePresentedKeyIsNotExactlyAConfiguredKey(string? presented)
    {
        TwoKeys().Find(presented).Should().BeNull();
    }

    // Grants are never inherited: the second key gets only its own permissions, not the first one's.
    [Fact]
    public void Find_ShouldReturnOnlyThatKeysPermissions_WhenAnotherKeyHoldsMore()
    {
        var identity = TwoKeys().Find(ReaderKey);

        identity!.Permissions.Should().NotContain(ApiPermission.PositionsWrite);
    }
}
