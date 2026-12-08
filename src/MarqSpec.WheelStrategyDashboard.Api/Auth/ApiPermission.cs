using System.Diagnostics.CodeAnalysis;

namespace MarqSpec.WheelStrategyDashboard.Api.Auth;

// reference: REQUIREMENTS.md §2 (permissions and groups), D-15, D-24
/// <summary>
/// The permissions an API key can hold (REQUIREMENTS.md §2). Each is granted per key, none includes another, and none
/// places, changes or cancels an order (D-8).
/// </summary>
[SuppressMessage("Naming", "CA1711", Justification = "REQUIREMENTS.md §2 names them permissions; not a code-access IPermission.")]
public enum ApiPermission
{
    /// <summary><c>scanner:read</c>: scan runs, their candidates and the rule sets a scan used (UC-1).</summary>
    ScannerRead,

    /// <summary><c>scanner:run</c>: start a scan, pause or resume the scan job (UC-1).</summary>
    ScannerRun,

    /// <summary><c>positions:read</c>: legs and cycles with their levels (UC-2).</summary>
    PositionsRead,

    /// <summary><c>positions:write</c>: record, edit and close legs and cycles (UC-2).</summary>
    PositionsWrite,

    /// <summary><c>rules:write</c>: create and change rule sets (UC-2, UC-3, UC-4).</summary>
    RulesWrite,

    /// <summary><c>history:read</c>: the accuracy measures (UC-3).</summary>
    HistoryRead,

    /// <summary><c>backtest:read</c>: past backtest runs and their results (UC-4).</summary>
    BacktestRead,

    /// <summary><c>backtest:run</c>: start and cancel a backtest and load its data (UC-4).</summary>
    BacktestRun,

    /// <summary><c>metrics:read</c>: the Prometheus metrics at <c>GET /metrics</c> (NFR-7, D-24).</summary>
    MetricsRead,
}

/// <summary>The wire names of <see cref="ApiPermission"/> and the permission groups of REQUIREMENTS.md §2.</summary>
public static class PermissionNames
{
    private static readonly IReadOnlySet<ApiPermission> Owner = Enum.GetValues<ApiPermission>().ToHashSet();

    private static readonly IReadOnlySet<ApiPermission> ReadOnly = new HashSet<ApiPermission>
    {
        ApiPermission.ScannerRead, ApiPermission.PositionsRead, ApiPermission.HistoryRead, ApiPermission.BacktestRead,
    };

    private static readonly Dictionary<string, ApiPermission> ByName =
        Enum.GetValues<ApiPermission>().ToDictionary(p => p.ToWireName(), StringComparer.Ordinal);

    /// <summary>The name a key's configuration and a route's policy use, e.g. <c>scanner:read</c>.</summary>
    public static string ToWireName(this ApiPermission permission) => permission switch
    {
        ApiPermission.ScannerRead => "scanner:read",
        ApiPermission.ScannerRun => "scanner:run",
        ApiPermission.PositionsRead => "positions:read",
        ApiPermission.PositionsWrite => "positions:write",
        ApiPermission.RulesWrite => "rules:write",
        ApiPermission.HistoryRead => "history:read",
        ApiPermission.BacktestRead => "backtest:read",
        ApiPermission.BacktestRun => "backtest:run",
        ApiPermission.MetricsRead => "metrics:read",
        _ => throw new ArgumentOutOfRangeException(nameof(permission), permission, "Not a permission REQUIREMENTS.md §2 defines."),
    };

    /// <summary>Parses an exact, case-sensitive wire name; anything else is refused.</summary>
    public static bool TryParse(string? name, out ApiPermission permission)
    {
        if (name is not null && ByName.TryGetValue(name, out permission))
        {
            return true;
        }

        permission = default;
        return false;
    }

    /// <summary>
    /// The permissions of a group (<c>Owner</c> or <c>ReadOnly</c>). A group is a convenience for issuing a key,
    /// not a role: the key holds the permissions, never the group.
    /// </summary>
    public static bool TryGetGroup(string? name, [NotNullWhen(true)] out IReadOnlySet<ApiPermission>? permissions)
    {
        permissions = name switch
        {
            "Owner" => Owner,
            "ReadOnly" => ReadOnly,
            _ => null,
        };
        return permissions is not null;
    }
}
