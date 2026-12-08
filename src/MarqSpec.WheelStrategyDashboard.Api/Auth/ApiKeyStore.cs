using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.Auth;

/// <summary>A key that matched: its operator label and exactly the permissions it holds.</summary>
public sealed record ApiKeyIdentity(string Name, IReadOnlySet<ApiPermission> Permissions);

/// <summary>
/// The configured keys, held as SHA-256 hashes. A presented key is hashed and compared against every entry in
/// constant time, so neither the comparison nor the number of entries checked depends on how much of a key
/// matched (NFR-1).
/// </summary>
public sealed class ApiKeyStore
{
    private readonly IReadOnlyList<(byte[] Hash, ApiKeyIdentity Identity)> _keys;

    /// <summary>
    /// Hashes every configured key once; options are validated at startup first. A blank slot is not a key, so it is
    /// not held.
    /// </summary>
    public ApiKeyStore(IOptions<ApiKeyOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _keys = options.Value.ConfiguredKeys()
            .Select(e => (Hash(e.Key), new ApiKeyIdentity(e.Name, Grants(e))))
            .ToList();
    }

    /// <summary>The identity whose key is exactly <paramref name="presentedKey"/>, or null.</summary>
    public ApiKeyIdentity? Find(string? presentedKey)
    {
        if (string.IsNullOrEmpty(presentedKey))
        {
            return null;
        }

        var presented = Hash(presentedKey);
        ApiKeyIdentity? match = null;
        foreach (var (hash, identity) in _keys)
        {
            // No early exit: every entry is compared whichever one matches.
            if (CryptographicOperations.FixedTimeEquals(presented, hash))
            {
                match = identity;
            }
        }

        return match;
    }

    private static byte[] Hash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));

    private static HashSet<ApiPermission> Grants(ApiKeyEntry entry)
    {
        var grants = new HashSet<ApiPermission>();
        if (PermissionNames.TryGetGroup(entry.Group, out var group))
        {
            grants.UnionWith(group);
        }

        foreach (var name in entry.Permissions)
        {
            if (PermissionNames.TryParse(name, out var permission))
            {
                grants.Add(permission);
            }
        }

        return grants;
    }
}
