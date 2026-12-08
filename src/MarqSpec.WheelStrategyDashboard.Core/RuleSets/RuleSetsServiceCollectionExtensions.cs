using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.WheelStrategyDashboard.Core.RuleSets;

/// <summary>Registers the rule-set service (FR-26).</summary>
public static class RuleSetsServiceCollectionExtensions
{
    /// <summary>Adds <see cref="IRuleSets"/>. The host registers <see cref="TimeProvider"/> and the store.</summary>
    public static IServiceCollection AddRuleSets(this IServiceCollection services) =>
        services.AddScoped<IRuleSets, RuleSetService>();
}
