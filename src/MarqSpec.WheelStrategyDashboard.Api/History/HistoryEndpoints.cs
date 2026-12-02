using System.Text.Json;
using System.Text.Json.Serialization;
using MarqSpec.WheelStrategyDashboard.Api.Auth;
using MarqSpec.WheelStrategyDashboard.Core.History;
using MarqSpec.WheelStrategyDashboard.Providers;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.History;

/// <summary>The JSON contracts of the History route, generated at build time (CONVENTIONS.md §3).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(HistoryView))]
[JsonSerializable(typeof(HttpValidationProblemDetails))]
[JsonSerializable(typeof(ProblemDetails))]
internal sealed partial class HistoryJsonContext : JsonSerializerContext;

// reference: REQUIREMENTS.md UC-3, FR-12, FR-20; CONVENTIONS.md §4.2;
/// <summary>
/// The History route: how accurate the dashboard's own figures have been, per ticker or overall. It reads the store
/// and nothing else; the market is read by <see cref="PutPathJob"/>, and nothing places an order (D-8).
/// </summary>
public static class HistoryEndpoints
{
    /// <summary>Registers the History service, the put-path reader and its job, their options and the JSON contracts.</summary>
    public static IServiceCollection AddHistoryApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<HistoryOptions>()
            .Bind(configuration.GetSection(HistoryOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddScoped<HistoryService>();
        services.AddScoped<PutPathReader>();
        services.AddHostedService<PutPathJob>();
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, HistoryJsonContext.Default));
        return services;
    }

    /// <summary>Maps <c>/api/history</c>.</summary>
    public static IEndpointRouteBuilder MapHistory(this IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/history").WithTags("History")
            .MapGet("/", MeasureAsync)
            .WithName("GetHistory")
            .WithSummary("Read how accurate the dashboard's figures have been.")
            .WithDescription(
                "Per ticker (`ticker`) or overall, over New York dates `from` to `to` (inclusive, `yyyy-MM-dd`): " +
                "projected against realized annualized return for each closed cycle linked to its scan candidate, with the " +
                "premium, collateral and DTE the projection came from; " +
                "the assignment rate by delta at entry, in buckets of 0.05; every scanned put followed to expiry " +
                "(expired worthless, assigned, or a price cutoff first), counted once however many scans showed it; " +
                "and how often each cutoff fired with the underlying's median change over the following trading days. " +
                "Every figure carries its sample size and is flagged `thin` under 20 (FR-20). A put is followed once " +
                "its path has been read, some weeks after expiry; until then it counts as not yet followed.")
            .Produces<HistoryView>()
            .ProducesValidationProblem()
            .RequirePermission(ApiPermission.HistoryRead);

        return app;
    }

    private static async Task<Results<Ok<HistoryView>, ValidationProblem>> MeasureAsync(
        HistoryService history, IOptions<HistoryOptions> options, string? ticker, DateOnly? from, DateOnly? to,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        string? underlying = null;
        if (!string.IsNullOrWhiteSpace(ticker))
        {
            if (Ticker.TryParse(ticker.Trim().ToUpperInvariant(), out var parsed))
            {
                underlying = parsed.Value;
            }
            else
            {
                errors["ticker"] = ["Enter a ticker such as SPY, or leave it out for every ticker."];
            }
        }

        if (from is { } first && to is { } last && first > last)
        {
            errors["to"] = ["The last date is before the first."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors, detail: "Validation: correct the fields named and send it again.", title: "Validation");
        }

        return TypedResults.Ok(await history.MeasureAsync(
            new HistoryQuery(underlying, from, to), options.Value.FollowingDays, cancellationToken));
    }
}
