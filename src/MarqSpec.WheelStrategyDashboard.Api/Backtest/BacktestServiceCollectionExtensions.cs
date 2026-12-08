using System.Text.Json;
using System.Text.Json.Serialization;
using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Alpaca;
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
        services.AddOptions<BacktestCacheJobOptions>()
            .Bind(configuration.GetSection(BacktestCacheJobOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton(sp =>
        {
            // The same choice AddMarketData makes: no Alpaca keys means the synthetic provider, and its bars must not
            // be stored under an Alpaca feed. 
            var alpaca = sp.GetRequiredService<IOptions<AlpacaOptions>>().Value;
            var feed = alpaca.HasCredentials ? BacktestFeeds.Alpaca(alpaca.StockFeed, alpaca.OptionFeed) : BacktestFeeds.Synthetic;
            return sp.GetRequiredService<IOptions<BacktestDataOptions>>().Value.ToSettings(feed);
        });
        services.AddScoped<BacktestDataLoader>();
        services.AddScoped<IBacktestCachePurge>(sp => sp.GetRequiredService<BacktestDataLoader>());
        services.AddScoped<BacktestService>();
        services.AddSingleton<BacktestCoordinator>();
        services.AddHostedService<BacktestStartup>();
        services.AddHostedService<BacktestCachePurgeJob>();
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, BacktestJsonContext.Default));
        return services;
    }
}
