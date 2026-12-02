using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.WheelStrategyDashboard.Core.Positions;

/// <summary>Registers the positions service (UC-2).</summary>
public static class PositionsServiceCollectionExtensions
{
    /// <summary>
    /// Adds <see cref="IWheelCycles"/>. The host registers <see cref="ICyclePrices"/>, <see cref="TimeProvider"/>
    /// and the store.
    /// </summary>
    public static IServiceCollection AddPositions(this IServiceCollection services) =>
        services.AddScoped<IWheelCycles, WheelCycleService>();
}
