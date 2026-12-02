using System.Text.Json;
using System.Text.Json.Serialization;
using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.Backtest;

/// <summary>The JSON contracts of the backtest routes, generated at build time (CONVENTIONS.md §3).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(BacktestRequest))]
[JsonSerializable(typeof(BacktestRunView))]
[JsonSerializable(typeof(IReadOnlyList<BacktestRunSummary>))]
[JsonSerializable(typeof(HttpValidationProblemDetails))]
[JsonSerializable(typeof(ProblemDetails))]
internal sealed partial class BacktestJsonContext : JsonSerializerContext;

// reference: REQUIREMENTS.md FR-13, FR-14;
/// <summary>The backtest's services: the market-data loader and its settings, the engine's service, the one-at-a-time coordinator and the JSON contracts.</summary>
public static class BacktestServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="BacktestDataLoader"/>, <see cref="BacktestService"/> and <see cref="BacktestCoordinator"/>,
    /// and binds <see cref="BacktestDataOptions"/>, checked at start-up.
    /// </summary>
    public static IServiceCollection AddBacktestApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<BacktestDataOptions>()
            .Bind(configuration.GetSection(BacktestDataOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<BacktestDataOptions>>().Value.ToSettings());
        services.AddScoped<BacktestDataLoader>();
        services.AddScoped<BacktestService>();
        services.AddSingleton<BacktestCoordinator>();
        services.AddHostedService<BacktestStartup>();
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, BacktestJsonContext.Default));
        return services;
    }
}
