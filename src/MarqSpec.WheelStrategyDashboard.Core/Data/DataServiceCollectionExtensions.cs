using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>Registers the product's Postgres store.</summary>
public static class DataServiceCollectionExtensions
{
    /// <summary>
    /// Adds <see cref="WheelDbContext"/> on Npgsql, reading the connection string from
    /// <paramref name="connectionString"/> when the context is first resolved.
    /// </summary>
    public static IServiceCollection AddWheelData(
        this IServiceCollection services, Func<IServiceProvider, string> connectionString)
    {
        ArgumentNullException.ThrowIfNull(connectionString);

        return services.AddDbContext<WheelDbContext>((provider, options) =>
            options.UseWheelPostgres(connectionString(provider)));
    }

    /// <summary>The one Npgsql configuration the host, the tests and the design-time factory share.</summary>
    public static DbContextOptionsBuilder UseWheelPostgres(this DbContextOptionsBuilder options, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(options);

        return options.UseNpgsql(connectionString, npgsql =>
            npgsql.MigrationsAssembly(typeof(WheelDbContext).Assembly.GetName().Name));
    }

    /// <inheritdoc cref="UseWheelPostgres(DbContextOptionsBuilder, string)"/>
    public static DbContextOptionsBuilder<WheelDbContext> UseWheelPostgres(
        this DbContextOptionsBuilder<WheelDbContext> options, string connectionString)
    {
        ((DbContextOptionsBuilder)options).UseWheelPostgres(connectionString);
        return options;
    }
}
