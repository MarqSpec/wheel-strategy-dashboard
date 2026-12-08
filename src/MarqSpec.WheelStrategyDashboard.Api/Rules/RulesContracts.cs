using System.Text.Json;
using System.Text.Json.Serialization;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using Microsoft.AspNetCore.Mvc;

namespace MarqSpec.WheelStrategyDashboard.Api.Rules;

/// <summary>A rule set as the user saves it: its name and every rule, none left out (FR-26).</summary>
/// <param name="Name">The name; 1 to 100 characters, unique among the rule sets regardless of case.</param>
/// <param name="Rules">The entry rules and the four cutoffs.</param>
public sealed record RuleSetRequest(string? Name, RulesRequest? Rules);

/// <summary>The entry rules and the four cutoffs.</summary>
public sealed record RulesRequest(EntryRulesRequest? Entry, CutoffsRequest? Cutoffs);

/// <summary>The rules an option must meet to be sold (FR-3); every range is inclusive.</summary>
/// <param name="MinDaysToExpiry">Fewest days to expiry; 0 to 1095.</param>
/// <param name="MaxDaysToExpiry">Most days to expiry; not below the fewest, at most 1095.</param>
/// <param name="MinDelta">Lowest absolute delta; above 0, at most 1.</param>
/// <param name="MaxDelta">Highest absolute delta; not below the lowest, at most 1.</param>
/// <param name="MinOpenInterest">Least open interest, in contracts; 0 to 1,000,000.</param>
/// <param name="MaxSpreadPercent">Widest bid-ask spread as a percentage of mid (10 is 10%); 0 to 1000.</param>
public sealed record EntryRulesRequest(
    int? MinDaysToExpiry,
    int? MaxDaysToExpiry,
    decimal? MinDelta,
    decimal? MaxDelta,
    int? MinOpenInterest,
    decimal? MaxSpreadPercent);

/// <summary>The four exit levels (FR-11).</summary>
/// <param name="ProfitTakePercent">The share of max profit at which the profit-take fires; above 0, at most 100.</param>
/// <param name="RollAtDaysToExpiry">The days to expiry at or below which the roll cutoff fires; 0 to 1095.</param>
/// <param name="RollWhenStrikeTested">Whether the cutoff that fires when the underlying reaches the strike is on.</param>
/// <param name="StopLossMultiple">The stop fires when the loss exceeds this × the premium; above 0, at most 100.</param>
public sealed record CutoffsRequest(
    decimal? ProfitTakePercent,
    int? RollAtDaysToExpiry,
    bool? RollWhenStrikeTested,
    decimal? StopLossMultiple);

/// <summary>The JSON contracts of the rule-set routes, generated at build time (CONVENTIONS.md §3).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(RuleSetRequest))]
[JsonSerializable(typeof(RuleSetView))]
[JsonSerializable(typeof(IReadOnlyList<RuleSetView>))]
[JsonSerializable(typeof(HttpValidationProblemDetails))]
[JsonSerializable(typeof(ProblemDetails))]
internal sealed partial class RulesJsonContext : JsonSerializerContext;
