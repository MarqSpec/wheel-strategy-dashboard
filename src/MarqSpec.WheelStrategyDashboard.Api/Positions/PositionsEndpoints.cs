using System.Text.Json;
using System.Text.Json.Serialization;
using MarqSpec.WheelStrategyDashboard.Api.Auth;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;
using MarqSpec.WheelStrategyDashboard.Providers;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MarqSpec.WheelStrategyDashboard.Api.Positions;

// reference: REQUIREMENTS.md UC-2, FR-8, FR-9, FR-10; CONVENTIONS.md §4.2;
/// <summary>
/// The Positions routes: the user's Wheel cycles and the legs they record by hand (D-3). Writes change only the
/// user's own records; no route places, changes or cancels an order (D-8).
/// </summary>
public static class PositionsEndpoints
{
    private static readonly Dictionary<string, LegKind> Kinds = new(StringComparer.Ordinal)
    {
        ["sellCashSecuredPut"] = LegKind.SellCashSecuredPut,
        ["sellCoveredCall"] = LegKind.SellCoveredCall,
        ["buyToClose"] = LegKind.BuyToClose,
        ["roll"] = LegKind.Roll,
        ["expire"] = LegKind.Expire,
        ["assignment"] = LegKind.Assignment,
        ["calledAway"] = LegKind.CalledAway,
        ["sharesSold"] = LegKind.SharesSold,
    };

    /// <summary>Registers the positions service, its price reader, its error mapping and its JSON contracts.</summary>
    public static IServiceCollection AddPositionsApi(this IServiceCollection services)
    {
        services.AddPositions();
        services.AddScoped<ICyclePrices, MarketCyclePrices>();
        services.AddExceptionHandler<PositionsExceptionHandler>();
        services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, PositionsJsonContext.Default);
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        });
        return services;
    }

    /// <summary>Maps <c>/api/positions</c> and <c>/api/rules</c>.</summary>
    public static IEndpointRouteBuilder MapPositions(this IEndpointRouteBuilder app)
    {
        var positions = app.MapGroup("/api/positions").WithTags("Positions");

        positions.MapGet("/cycles", ListCyclesAsync)
            .WithName("ListCycles")
            .WithSummary("List Wheel cycles, newest first.")
            .WithDescription(
                "Each cycle with its legs, net premium, cost basis, breakeven and, while open, its four cutoff levels " +
                "against the latest prices and which have been hit. `state` is `open`, `closed`, `void` or omitted for every " +
                "cycle (open and closed leave void cycles out); " +
                "`limit` defaults to 50, at most 200; pass the response's `nextCursor` as `cursor` for the next page. " +
                "A price the market-data provider could not give is null.")
            .Produces<CyclePage>()
            .ProducesValidationProblem()
            .RequirePermission(ApiPermission.PositionsRead);

        positions.MapGet("/cycles/{cycleId:long}", GetCycleAsync)
            .WithName("GetCycle")
            .WithSummary("Read one Wheel cycle.")
            .WithDescription("The cycle as `ListCycles` shows it.")
            .Produces<CycleView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(ApiPermission.PositionsRead);

        positions.MapPost("/cycles", OpenCycleAsync)
            .WithName("OpenCycle")
            .WithSummary("Open a cycle with the cash-secured put that starts it.")
            .WithDescription(
                "Records a put already sold at the broker; nothing is sent to the broker (D-8). `ruleSetId` omitted " +
                "uses the default rule set. A wrong or missing term is refused on its field (`underlying`, `kind`, " +
                "`strike`, `expiry`, `contracts`, `premiumPerShare`, `fees`, `filledAt`, `ruleSetId`, `scanCandidateId`).")
            .Accepts<OpenCycleRequestBody>("application/json")
            .Produces<CycleView>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .RequirePermission(ApiPermission.PositionsWrite);

        positions.MapPost("/cycles/{cycleId:long}/legs", RecordLegAsync)
            .WithName("RecordLeg")
            .WithSummary("Record a leg of a cycle.")
            .WithDescription(
                "Records a trade already made at the broker; nothing is sent to the broker (D-8). The leg may fill " +
                "before legs already recorded. A leg that cannot follow the ones before it, such as a covered call " +
                "with no shares held, is refused on `kind`; a leg it would make illegal later in the cycle is named " +
                "under `legs` (FR-8).")
            .Accepts<LegRequest>("application/json")
            .Produces<CycleView>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(ApiPermission.PositionsWrite);

        positions.MapPut("/cycles/{cycleId:long}/legs/{legId:long}", EditLegAsync)
            .WithName("EditLeg")
            .WithSummary("Correct a recorded leg.")
            .WithDescription(
                "Replaces every term of the leg, its kind included; the whole cycle must still be legal, and is " +
                "refused as `RecordLeg` describes otherwise. The leg's terms before the edit are kept and listed by " +
                "`ListLegRevisions`; a void leg is restored before it is edited.")
            .Accepts<LegRequest>("application/json")
            .Produces<CycleView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(ApiPermission.PositionsWrite);

        positions.MapPost("/cycles/{cycleId:long}/legs/{legId:long}/void", VoidLegAsync)
            .WithName("VoidLeg")
            .WithSummary("Mark a leg recorded by mistake void.")
            .WithDescription(
                "Nothing is deleted: the leg stays on record and listed with `voidedAt`, and the cycle's state and " +
                "money are worked out without it. Refused under `legs` when a later leg needs it or it is the cycle's " +
                "only leg. `reason` is optional. Voiding a void leg changes nothing.")
            .Accepts<VoidRequest>("application/json")
            .Produces<CycleView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(ApiPermission.PositionsWrite);

        positions.MapPost("/cycles/{cycleId:long}/legs/{legId:long}/restore", RestoreLegAsync)
            .WithName("RestoreLeg")
            .WithSummary("Count a void leg again.")
            .WithDescription(
                "The whole cycle must still be legal with the leg back, and is refused as `RecordLeg` describes " +
                "otherwise. Restoring a leg that counts changes nothing.")
            .Produces<CycleView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(ApiPermission.PositionsWrite);

        positions.MapGet("/cycles/{cycleId:long}/legs/{legId:long}/revisions", ListLegRevisionsAsync)
            .WithName("ListLegRevisions")
            .WithSummary("A leg's terms before each change made to it.")
            .WithDescription("Oldest first: one entry for each edit, void and restore, holding the leg's terms just before it.")
            .Produces<IReadOnlyList<LegRevisionView>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(ApiPermission.PositionsRead);

        positions.MapPost("/cycles/{cycleId:long}/void", VoidCycleAsync)
            .WithName("VoidCycle")
            .WithSummary("Mark a cycle recorded by mistake void.")
            .WithDescription(
                "Nothing is deleted: the cycle and its legs stay on record, it is listed only under `state=void`, " +
                "counts towards no outcome and takes no leg until it is restored. `reason` is optional. Each void " +
                "is kept and listed by `ListCycleRevisions`; voiding a void cycle changes nothing and keeps nothing.")
            .Accepts<VoidRequest>("application/json")
            .Produces<CycleView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(ApiPermission.PositionsWrite);

        positions.MapPost("/cycles/{cycleId:long}/restore", RestoreCycleAsync)
            .WithName("RestoreCycle")
            .WithSummary("Count a void cycle again.")
            .WithDescription(
                "Each restore is kept and listed by `ListCycleRevisions`, with the reason the void carried; restoring " +
                "a cycle that counts changes nothing and keeps nothing.")
            .Produces<CycleView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(ApiPermission.PositionsWrite);

        positions.MapGet("/cycles/{cycleId:long}/revisions", ListCycleRevisionsAsync)
            .WithName("ListCycleRevisions")
            .WithSummary("Each void and restore of a cycle.")
            .WithDescription("Oldest first: when the cycle was voided or restored, and the void's reason.")
            .Produces<IReadOnlyList<CycleRevisionView>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(ApiPermission.PositionsRead);

        positions.MapPut("/cycles/{cycleId:long}/scan-candidate", LinkScanCandidateAsync)
            .WithName("LinkScanCandidate")
            .WithSummary("Link a cycle to the scan candidate it was opened from.")
            .WithDescription(
                "Lets History compare the projected return with the realized one (FR-10). The candidate must be for " +
                "the cycle's ticker; `scanCandidateId` null unlinks it.")
            .Accepts<ScanLinkRequest>("application/json")
            .Produces<CycleView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(ApiPermission.PositionsWrite);

        app.MapGroup("/api/rules").WithTags("Rules")
            .MapGet("/", ListRuleSetsAsync)
            .WithName("ListRuleSets")
            .WithSummary("List the saved rule sets.")
            .WithDescription(
                "Every saved rule set by name, with its entry rules and its four cutoffs (FR-11). The default rule " +
                "set is saved when a cycle first opens without naming one.")
            .Produces<IReadOnlyList<RuleSetView>>()
            .RequirePermission(ApiPermission.PositionsRead);

        return app;
    }

    private static async Task<Ok<CyclePage>> ListCyclesAsync(
        IWheelCycles cycles, string? state, int? limit, long? cursor, CancellationToken cancellationToken)
    {
        var filter = state switch
        {
            null or "" => CycleFilter.All,
            "open" => CycleFilter.Open,
            "closed" => CycleFilter.Closed,
            "void" => CycleFilter.Void,
            _ => throw PositionsException.Validation("state", "The state must be open, closed or void."),
        };
        return TypedResults.Ok(await cycles.ListAsync(filter, limit ?? IWheelCycles.DefaultLimit, cursor, cancellationToken));
    }

    private static async Task<Ok<CycleView>> GetCycleAsync(IWheelCycles cycles, long cycleId, CancellationToken cancellationToken) =>
        TypedResults.Ok(await cycles.GetAsync(cycleId, cancellationToken));

    private static async Task<Created<CycleView>> OpenCycleAsync(
        IWheelCycles cycles, OpenCycleRequestBody body, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (!Ticker.TryParse(body.Underlying?.Trim().ToUpperInvariant(), out var ticker))
        {
            errors["underlying"] = ["Enter a ticker such as SPY."];
        }

        var leg = ToInput(body.Leg ?? new LegRequest(null, null, null, null, null, null, null, null, null), errors);
        if (errors.Count > 0)
        {
            throw PositionsException.Validation(errors);
        }

        var view = await cycles.OpenAsync(
            new OpenCycleRequest(ticker.Value, body.RuleSetId, body.ScanCandidateId, leg!), cancellationToken);
        return TypedResults.Created($"/api/positions/cycles/{view.Id}", view);
    }

    private static async Task<Created<CycleView>> RecordLegAsync(
        IWheelCycles cycles, long cycleId, LegRequest body, CancellationToken cancellationToken)
    {
        var view = await cycles.RecordLegAsync(cycleId, Parse(body), cancellationToken);
        return TypedResults.Created($"/api/positions/cycles/{view.Id}", view);
    }

    private static async Task<Ok<CycleView>> EditLegAsync(
        IWheelCycles cycles, long cycleId, long legId, LegRequest body, CancellationToken cancellationToken) =>
        TypedResults.Ok(await cycles.EditLegAsync(cycleId, legId, Parse(body), cancellationToken));

    private static async Task<Ok<CycleView>> VoidLegAsync(
        IWheelCycles cycles, long cycleId, long legId, VoidRequest? body, CancellationToken cancellationToken) =>
        TypedResults.Ok(await cycles.VoidLegAsync(cycleId, legId, body?.Reason, cancellationToken));

    private static async Task<Ok<CycleView>> RestoreLegAsync(
        IWheelCycles cycles, long cycleId, long legId, CancellationToken cancellationToken) =>
        TypedResults.Ok(await cycles.RestoreLegAsync(cycleId, legId, cancellationToken));

    private static async Task<Ok<IReadOnlyList<LegRevisionView>>> ListLegRevisionsAsync(
        IWheelCycles cycles, long cycleId, long legId, CancellationToken cancellationToken) =>
        TypedResults.Ok(await cycles.ListLegRevisionsAsync(cycleId, legId, cancellationToken));

    private static async Task<Ok<IReadOnlyList<CycleRevisionView>>> ListCycleRevisionsAsync(
        IWheelCycles cycles, long cycleId, CancellationToken cancellationToken) =>
        TypedResults.Ok(await cycles.ListCycleRevisionsAsync(cycleId, cancellationToken));

    private static async Task<Ok<CycleView>> VoidCycleAsync(
        IWheelCycles cycles, long cycleId, VoidRequest? body, CancellationToken cancellationToken) =>
        TypedResults.Ok(await cycles.VoidCycleAsync(cycleId, body?.Reason, cancellationToken));

    private static async Task<Ok<CycleView>> RestoreCycleAsync(IWheelCycles cycles, long cycleId, CancellationToken cancellationToken) =>
        TypedResults.Ok(await cycles.RestoreCycleAsync(cycleId, cancellationToken));

    private static async Task<Ok<CycleView>> LinkScanCandidateAsync(
        IWheelCycles cycles, long cycleId, ScanLinkRequest body, CancellationToken cancellationToken) =>
        TypedResults.Ok(await cycles.LinkScanCandidateAsync(cycleId, body.ScanCandidateId, cancellationToken));

    private static async Task<Ok<IReadOnlyList<RuleSetView>>> ListRuleSetsAsync(
        IWheelCycles cycles, CancellationToken cancellationToken) =>
        TypedResults.Ok(await cycles.ListRuleSetsAsync(cancellationToken));

    private static LegInput Parse(LegRequest body)
    {
        var errors = new Dictionary<string, string[]>();
        var leg = ToInput(body, errors);
        return errors.Count > 0 ? throw PositionsException.Validation(errors) : leg!;
    }

    // The checks only the wire can fail: an unknown kind and a missing fill time. Every other term is checked
    // with the cycle, in LegSequence.
    private static LegInput? ToInput(LegRequest body, Dictionary<string, string[]> errors)
    {
        LegKind? kind = body.Kind is { } name && Kinds.TryGetValue(name, out var parsed) ? parsed : null;
        if (kind is null)
        {
            errors["kind"] = [$"The kind must be one of {string.Join(", ", Kinds.Keys)}."];
        }

        if (body.FilledAt is null)
        {
            errors["filledAt"] = ["Enter the fill time."];
        }

        return kind is { } k && body.FilledAt is { } filledAt
            ? new LegInput(
                k, filledAt, body.Fees ?? 0m, body.Contracts, body.Strike, body.Expiry, body.PremiumPerShare, body.BuyBackPerShare,
                body.SalePricePerShare)
            : null;
    }
}
