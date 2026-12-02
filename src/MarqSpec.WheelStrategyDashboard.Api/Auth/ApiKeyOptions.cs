namespace MarqSpec.WheelStrategyDashboard.Api.Auth;

/// <summary>
/// The API keys, bound from the <c>ApiKeys</c> section — in practice the environment
/// (<c>ApiKeys__Keys__0__Key</c>, …), never a committed file. Validated at startup by
/// <see cref="ApiKeyOptionsValidator"/>: with no usable key the API does not start (NFR-1).
/// </summary>
public sealed class ApiKeyOptions
{
    /// <summary>The configuration section the options bind from.</summary>
    public const string SectionName = "ApiKeys";

    /// <summary>Every key the API accepts.</summary>
    public IList<ApiKeyEntry> Keys { get; init; } = [];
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
