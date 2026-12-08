namespace MarqSpec.WheelStrategyDashboard.Api.Auth;

/// <summary>
/// The API keys, bound from the <c>ApiKeys</c> section — in practice the environment
/// (<c>ApiKeys__Keys__0__Key</c>, …), never a committed file. Validated at startup by
/// <see cref="ApiKeyOptionsValidator"/>. With no configured key the API serves without one, in every environment
/// (D-18). A configured key is required on every request. Nothing in the request decides which.
/// </summary>
public sealed class ApiKeyOptions
{
    /// <summary>The configuration section the options bind from.</summary>
    public const string SectionName = "ApiKeys";

    /// <summary>Every key the API accepts. An entry with no name, key, group or permission is ignored.</summary>
    public IList<ApiKeyEntry> Keys { get; init; } = [];

    /// <summary>True when a caller must present a key: at least one entry was configured.</summary>
    public static bool KeyIsRequired(ApiKeyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.ConfiguredKeys().Any();
    }

    /// <summary>The entries an operator actually configured. Compose leaves an empty slot when no key is set.</summary>
    public IEnumerable<ApiKeyEntry> ConfiguredKeys() => Keys.Where(entry => !IsPlaceholder(entry));

    private static bool IsPlaceholder(ApiKeyEntry entry) =>
        string.IsNullOrWhiteSpace(entry.Name)
        && string.IsNullOrWhiteSpace(entry.Key)
        && string.IsNullOrWhiteSpace(entry.Group)
        && (entry.Permissions?.All(string.IsNullOrWhiteSpace) ?? true);
}

/// <summary>One API key and the permissions it holds.</summary>
public sealed class ApiKeyEntry
{
    /// <summary>A label for the operator (e.g. <c>owner</c>); unique, never logged, never sent to a caller.</summary>
    public string Name { get; init; } = "";

    /// <summary>The secret a caller presents in <c>X-Api-Key</c>. Held in memory only as its SHA-256 hash.</summary>
    public string Key { get; init; } = "";

    /// <summary>Optional permission group (<c>Owner</c> or <c>ReadOnly</c>) whose permissions the key holds.</summary>
    public string? Group { get; init; }

    /// <summary>Permissions by wire name (<c>scanner:read</c>, …), held in addition to the group's.</summary>
    public IList<string> Permissions { get; init; } = [];
}
