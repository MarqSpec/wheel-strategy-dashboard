using System.Text.Json;
using MarqSpec.WheelStrategyDashboard.Providers.Alpaca;
using MarqSpec.WheelStrategyDashboard.Providers.Synthetic;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Refit;

namespace MarqSpec.WheelStrategyDashboard.Providers;

/// <summary>Registers the market-data provider the host reads through.</summary>
public static class MarketDataServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IMarketDataProvider"/>: Alpaca when both <c>Alpaca__KeyId</c> and <c>Alpaca__SecretKey</c>
    /// are configured, otherwise the synthetic market (UC-5). Both option sets are validated on start, so a key without
    /// its secret, a non-https URL or an unknown feed stops the host before it serves.
    /// </summary>
    public static IServiceCollection AddMarketData(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<SyntheticMarketOptions>()
            .Bind(configuration.GetSection(SyntheticMarketOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<AlpacaOptions>, AlpacaOptionsValidator>();
        services.AddOptions<AlpacaOptions>()
            .Bind(configuration.GetSection(AlpacaOptions.SectionName))
            .ValidateOnStart();

        var alpaca = configuration.GetSection(AlpacaOptions.SectionName).Get<AlpacaOptions>() ?? new AlpacaOptions();
        return alpaca.HasCredentials
            ? services.AddAlpaca()
            : services.AddSingleton<IMarketDataProvider, SyntheticMarketDataProvider>();
    }

    private static IServiceCollection AddAlpaca(this IServiceCollection services)
    {
        var settings = new RefitSettings(new SystemTextJsonContentSerializer(
            new JsonSerializerOptions(AlpacaJsonContext.Default.Options)));
        services.AddTransient<AlpacaAuthHandler>();
        services.AddRefitGeneratedClient<IAlpacaMarketDataApi>(settings)
            .ConfigureHttpClient((provider, client) => client.BaseAddress = Alpaca(provider).DataBaseUrl)
            .AddAlpacaPipeline();
        services.AddRefitGeneratedClient<IAlpacaReferenceApi>(settings)
            .ConfigureHttpClient((provider, client) => client.BaseAddress = Alpaca(provider).TradingBaseUrl)
            .AddAlpacaPipeline();

        // Transient, so the typed clients' handlers rotate as the client factory intends.
        return services.AddTransient<IMarketDataProvider>(provider => new AlpacaMarketDataProvider(
            provider.GetRequiredService<IAlpacaMarketDataApi>(),
            provider.GetRequiredService<IAlpacaReferenceApi>(),
            provider.GetRequiredService<IOptions<AlpacaOptions>>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<AlpacaMarketDataProvider>>()));
    }

    /// <summary>
    /// Resilience outermost (CONVENTIONS.md §5), then the credential, on every attempt. The client's own
    /// logging redacts both credential headers at every level.
    /// </summary>
    private static IHttpClientBuilder AddAlpacaPipeline(this IHttpClientBuilder client)
    {
        client.AddStandardResilienceHandler()
            .Configure((resilience, provider) =>
            {
                var options = Alpaca(provider);
                resilience.AttemptTimeout.Timeout = options.AttemptTimeout;
                resilience.Retry.MaxRetryAttempts = 3;
                resilience.Retry.Delay = options.RetryDelay;
                resilience.Retry.UseJitter = true;
                resilience.CircuitBreaker.SamplingDuration = Max(TimeSpan.FromSeconds(30), 2 * options.AttemptTimeout);
                resilience.TotalRequestTimeout.Timeout = Max(TimeSpan.FromSeconds(60), options.AttemptTimeout);
            });
        return client
            .AddHttpMessageHandler<AlpacaAuthHandler>()
            .RedactLoggedHeaders([AlpacaAuthHandler.KeyIdHeader, AlpacaAuthHandler.SecretKeyHeader]);
    }

    private static AlpacaOptions Alpaca(IServiceProvider provider) =>
        provider.GetRequiredService<IOptions<AlpacaOptions>>().Value;

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
