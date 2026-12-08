using MarqSpec.WheelStrategyDashboard.Api.Auth;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.RuleSets;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MarqSpec.WheelStrategyDashboard.Api.Rules;

// reference: REQUIREMENTS.md FR-11, FR-26, §2 (rules:write); D-30;
/// <summary>
/// The rule-set routes. Reads need <c>positions:read</c>; creating, editing and archiving need <c>rules:write</c>.
/// An edit saves the next version and changes none already saved; nothing is deleted, so there is no delete route.
/// </summary>
public static class RulesEndpoints
{
    /// <summary>Registers the rule-set service, its error mapping and its JSON contracts.</summary>
    public static IServiceCollection AddRulesApi(this IServiceCollection services)
    {
        services.AddRuleSets();
        services.AddExceptionHandler<RulesExceptionHandler>();
        services.ConfigureHttpJsonOptions(options => options.SerializerOptions.TypeInfoResolverChain.Insert(0, RulesJsonContext.Default));
        return services;
    }

    /// <summary>Maps <c>/api/rules</c>.</summary>
    public static IEndpointRouteBuilder MapRules(this IEndpointRouteBuilder app)
    {
        var rules = app.MapGroup("/api/rules").WithTags("Rules");

        rules.MapGet("/", ListRuleSetsAsync)
            .WithName("ListRuleSets")
            .WithSummary("List the saved rule sets.")
            .WithDescription(
                "Each rule set's newest version by name, with its entry rules and its four cutoffs (FR-11); archived " +
                "ones only with `archived=true`. The default rule set is saved when a cycle, scan or backtest first " +
                "runs without naming one.")
            .Produces<IReadOnlyList<RuleSetView>>()
            .ProducesValidationProblem()
            .RequirePermission(ApiPermission.PositionsRead);

        rules.MapGet("/{ruleSetId:long}/versions", ListRuleSetVersionsAsync)
            .WithName("ListRuleSetVersions")
            .WithSummary("Every version of a rule set.")
            .WithDescription(
                "Oldest first, for the rule set that `ruleSetId`, any of its versions, belongs to. A version is never " +
                "changed once saved: the scans, cycles and backtests that used it keep it (D-30).")
            .Produces<IReadOnlyList<RuleSetView>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(ApiPermission.PositionsRead);

        rules.MapPost("/", CreateRuleSetAsync)
            .WithName("CreateRuleSet")
            .WithSummary("Save a new rule set.")
            .WithDescription(
                "Every rule is required; a missing or out-of-bounds one is refused on its field " +
                "(`name`, `rules.entry.minDelta`, `rules.cutoffs.stopLossMultiple`, …) with the bound it broke " +
                "(FR-26). The name is unique among the rule sets, regardless of case.")
            .Accepts<RuleSetRequest>("application/json")
            .Produces<RuleSetView>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .RequirePermission(ApiPermission.RulesWrite);

        rules.MapPost("/{ruleSetId:long}/versions", EditRuleSetAsync)
            .WithName("EditRuleSet")
            .WithSummary("Rename or change a rule set: save its next version.")
            .WithDescription(
                "`ruleSetId` must be the rule set's newest version; an older one, or an archived rule set, is 409. " +
                "The body is refused as `CreateRuleSet` describes. The version named is kept as it was, and so is " +
                "everything that used it: an open cycle stays on it, and new work takes the new version (D-30). " +
                "With nothing changed, nothing is saved and the version named is returned with 200. The Default " +
                "rule set keeps its name.")
            .Accepts<RuleSetRequest>("application/json")
            .Produces<RuleSetView>(StatusCodes.Status201Created)
            .Produces<RuleSetView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(ApiPermission.RulesWrite);

        rules.MapPost("/{ruleSetId:long}/archive", ArchiveRuleSetAsync)
            .WithName("ArchiveRuleSet")
            .WithSummary("Archive a rule set.")
            .WithDescription(
                "Nothing is deleted: no new cycle, scan or backtest can pick it, and the cycles, scans and backtests " +
                "that already use it keep working, a scheduled scan included. `ruleSetId` must be the newest " +
                "version, else 409; the Default rule set cannot be archived (409). Archiving an archived rule set " +
                "changes nothing.")
            .Produces<RuleSetView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(ApiPermission.RulesWrite);

        return app;
    }

    private static async Task<Ok<IReadOnlyList<RuleSetView>>> ListRuleSetsAsync(
        IRuleSets sets, bool? archived, CancellationToken cancellationToken) =>
        TypedResults.Ok(await sets.ListAsync(archived ?? false, cancellationToken));

    private static async Task<Ok<IReadOnlyList<RuleSetView>>> ListRuleSetVersionsAsync(
        IRuleSets sets, long ruleSetId, CancellationToken cancellationToken) =>
        TypedResults.Ok(await sets.ListVersionsAsync(ruleSetId, cancellationToken));

    private static async Task<Created<RuleSetView>> CreateRuleSetAsync(
        IRuleSets sets, RuleSetRequest body, CancellationToken cancellationToken)
    {
        var view = await sets.CreateAsync(Parse(body), cancellationToken);
        return TypedResults.Created($"/api/rules/{view.Id}/versions", view);
    }

    private static async Task<Results<Created<RuleSetView>, Ok<RuleSetView>>> EditRuleSetAsync(
        IRuleSets sets, long ruleSetId, RuleSetRequest body, CancellationToken cancellationToken)
    {
        var view = await sets.EditAsync(ruleSetId, Parse(body), cancellationToken);
        return view.Id == ruleSetId
            ? TypedResults.Ok(view)
            : TypedResults.Created($"/api/rules/{view.Id}/versions", view);
    }

    private static async Task<Ok<RuleSetView>> ArchiveRuleSetAsync(IRuleSets sets, long ruleSetId, CancellationToken cancellationToken) =>
        TypedResults.Ok(await sets.ArchiveAsync(ruleSetId, cancellationToken));

    // Every rule is required: a rule left out is refused on its field, never filled with its default.
    internal static RuleSetInput Parse(RuleSetRequest? body)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var entry = body?.Rules?.Entry;
        var cutoffs = body?.Rules?.Cutoffs;
        T Required<T>(T? value, string field)
            where T : struct
        {
            if (value is { } present)
            {
                return present;
            }

            errors[field] = ["Enter a value."];
            return default;
        }

        if (body?.Rules is null)
        {
            errors["rules"] = ["A rule set needs its entry rules and its cutoffs."];
        }
        else
        {
            if (entry is null)
            {
                errors["rules.entry"] = ["Enter the entry rules."];
            }

            if (cutoffs is null)
            {
                errors["rules.cutoffs"] = ["Enter the cutoffs."];
            }
        }

        var rules = new RuleSet
        {
            Entry = entry is null ? new EntryRules() : new EntryRules
            {
                MinDaysToExpiry = Required(entry.MinDaysToExpiry, "rules.entry.minDaysToExpiry"),
                MaxDaysToExpiry = Required(entry.MaxDaysToExpiry, "rules.entry.maxDaysToExpiry"),
                MinDelta = Required(entry.MinDelta, "rules.entry.minDelta"),
                MaxDelta = Required(entry.MaxDelta, "rules.entry.maxDelta"),
                MinOpenInterest = Required(entry.MinOpenInterest, "rules.entry.minOpenInterest"),
                MaxSpreadPercent = Required(entry.MaxSpreadPercent, "rules.entry.maxSpreadPercent"),
            },
            Cutoffs = cutoffs is null ? new Cutoffs() : new Cutoffs
            {
                ProfitTakePercent = Required(cutoffs.ProfitTakePercent, "rules.cutoffs.profitTakePercent"),
                RollAtDaysToExpiry = Required(cutoffs.RollAtDaysToExpiry, "rules.cutoffs.rollAtDaysToExpiry"),
                RollWhenStrikeTested = Required(cutoffs.RollWhenStrikeTested, "rules.cutoffs.rollWhenStrikeTested"),
                StopLossMultiple = Required(cutoffs.StopLossMultiple, "rules.cutoffs.stopLossMultiple"),
            },
        };
        var input = new RuleSetInput(body?.Name ?? string.Empty, rules);
        foreach (var (field, messages) in input.Errors())
        {
            errors.TryAdd(field, messages);
        }

        return errors.Count > 0 ? throw RuleSetException.Validation(errors) : input;
    }
}
