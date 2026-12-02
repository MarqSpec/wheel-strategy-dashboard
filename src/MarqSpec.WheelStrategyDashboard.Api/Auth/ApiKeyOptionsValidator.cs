using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.Auth;

/// <summary>
/// Refuses API-key configuration the API cannot run on safely: no key, a blank, short or padded key, a missing or
/// repeated name, a key shared by two entries, an unknown group or permission, or a key that holds nothing.
/// Failure messages name the entry by its name or index and never echo a configured value, since startup prints
/// them (NFR-2).
/// </summary>
public sealed class ApiKeyOptionsValidator : IValidateOptions<ApiKeyOptions>
{
    /// <summary>The shortest key accepted: 32 characters (<c>openssl rand -hex 32</c> gives 64).</summary>
    public const int MinimumKeyLength = 32;

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, ApiKeyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Keys.Count == 0)
        {
            return ValidateOptionsResult.Fail(
                "ApiKeys: no API key is configured; set ApiKeys__Keys__0__Name, ApiKeys__Keys__0__Key and "
                + "ApiKeys__Keys__0__Group or ApiKeys__Keys__0__Permissions__0 (README.md, DEPLOYMENT.md §3).");
        }

        var failures = new List<string>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < options.Keys.Count; i++)
        {
            var entry = options.Keys[i];
            var label = string.IsNullOrWhiteSpace(entry.Name) ? $"ApiKeys:Keys:{i}" : $"ApiKeys key '{entry.Name}'";

            if (string.IsNullOrWhiteSpace(entry.Name))
            {
                failures.Add($"{label} has no name.");
            }
            else if (!names.Add(entry.Name))
            {
                failures.Add($"{label} is named more than once.");
            }

            ValidateKey(entry, label, i, hashes, failures);
            ValidateGrants(entry, label, failures);
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void ValidateKey(
        ApiKeyEntry entry, string label, int index, Dictionary<string, string> hashes, List<string> failures)
    {
        if (string.IsNullOrWhiteSpace(entry.Key))
        {
            failures.Add($"{label} has no key.");
            return;
        }

        if (entry.Key.Trim().Length != entry.Key.Length)
        {
            failures.Add($"{label} has a key that starts or ends with whitespace.");
        }

        if (entry.Key.Length < MinimumKeyLength)
        {
            failures.Add($"{label} has a key shorter than the minimum; use at least {MinimumKeyLength} characters.");
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry.Key)));
        if (hashes.TryGetValue(hash, out var first))
        {
            failures.Add($"{label} has the same key as {first}.");
        }
        else
        {
            hashes[hash] = string.IsNullOrWhiteSpace(entry.Name) ? $"ApiKeys:Keys:{index}" : $"'{entry.Name}'";
        }
    }

    private static void ValidateGrants(ApiKeyEntry entry, string label, List<string> failures)
    {
        if (entry.Group is null && entry.Permissions.Count == 0)
        {
            failures.Add($"{label} holds no permission; set its Group or Permissions.");
        }

        if (entry.Group is not null && !PermissionNames.TryGetGroup(entry.Group, out _))
        {
            failures.Add($"{label} names an unknown group; use Owner or ReadOnly.");
        }

        for (var p = 0; p < entry.Permissions.Count; p++)
        {
            if (!PermissionNames.TryParse(entry.Permissions[p], out _))
            {
                failures.Add($"{label} lists an unknown permission at index {p}; use the names in REQUIREMENTS.md §2.");
            }
        }
    }
}
