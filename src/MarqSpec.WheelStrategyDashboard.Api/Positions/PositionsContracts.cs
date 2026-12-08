using System.Text.Json;
using System.Text.Json.Serialization;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using Microsoft.AspNetCore.Mvc;

namespace MarqSpec.WheelStrategyDashboard.Api.Positions;

/// <summary>
/// A leg as the user enters it: a trade already made at the broker (D-8). Prices are per share and fees are in
/// dollars for the whole leg. Which terms a leg needs depends on its kind; a missing one is refused on its field.
/// </summary>
/// <param name="Kind">
/// <c>sellCashSecuredPut</c>, <c>sellCoveredCall</c>, <c>buyToClose</c>, <c>roll</c>, <c>expire</c>,
/// <c>assignment</c>, <c>calledAway</c> or <c>sharesSold</c>.
/// </param>
/// <param name="FilledAt">When the trade filled, ISO 8601 with an offset.</param>
/// <param name="Fees">Fees and commissions for the leg, in dollars; 0 when omitted. An expiry has none.</param>
/// <param name="Contracts">
/// Contracts sold, bought back or rolled; for an expiry, assignment or called away, the contracts settled, every open
/// contract when omitted, and the rest stay open; not used by shares sold.
/// </param>
/// <param name="Strike">The strike sold (the new strike for a roll).</param>
/// <param name="Expiry">The expiry sold (the new expiry for a roll), <c>yyyy-MM-dd</c>.</param>
/// <param name="PremiumPerShare">The premium received for the option sold.</param>
/// <param name="BuyBackPerShare">The price paid to buy the open option back (buy to close, roll).</param>
/// <param name="SalePricePerShare">
/// The price every share held was sold at (shares sold); the leg needs no option open and closes the cycle.
/// </param>
public sealed record LegRequest(
    string? Kind,
    DateTimeOffset? FilledAt,
    decimal? Fees,
    int? Contracts,
    decimal? Strike,
    DateOnly? Expiry,
    decimal? PremiumPerShare,
    decimal? BuyBackPerShare,
    decimal? SalePricePerShare = null);

/// <summary>A new cycle and its first leg, a cash-secured put.</summary>
/// <param name="Underlying">The ticker, such as <c>SPY</c>.</param>
/// <param name="RuleSetId">A version of the saved rule set whose cutoffs apply; the cycle takes its set's newest version (D-30). Omit for the default rule set.</param>
/// <param name="ScanCandidateId">The scan candidate the put was chosen from (FR-10); optional.</param>
/// <param name="Leg">The cash-secured put.</param>
public sealed record OpenCycleRequestBody(string? Underlying, long? RuleSetId, long? ScanCandidateId, LegRequest? Leg);

/// <summary>The scan candidate a cycle came from; null unlinks it.</summary>
public sealed record ScanLinkRequest(long? ScanCandidateId);

/// <summary>Why a leg or cycle is marked void; optional, at most 200 characters.</summary>
public sealed record VoidRequest(string? Reason);

/// <summary>The JSON contracts of the positions routes, generated at build time (CONVENTIONS.md §3).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(LegRequest))]
[JsonSerializable(typeof(OpenCycleRequestBody))]
[JsonSerializable(typeof(ScanLinkRequest))]
[JsonSerializable(typeof(VoidRequest))]
[JsonSerializable(typeof(IReadOnlyList<LegRevisionView>))]
[JsonSerializable(typeof(IReadOnlyList<CycleRevisionView>))]
[JsonSerializable(typeof(CycleView))]
[JsonSerializable(typeof(CyclePage))]
[JsonSerializable(typeof(HttpValidationProblemDetails))]
[JsonSerializable(typeof(ProblemDetails))]
internal sealed partial class PositionsJsonContext : JsonSerializerContext;
