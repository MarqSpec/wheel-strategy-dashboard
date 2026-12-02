using MarqSpec.WheelStrategyDashboard.Core.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;

/// <summary>
/// A throwaway database on the Postgres that <c>Database__ConnectionString</c> names (compose locally, the
/// service container in CI), migrated once with the committed migrations and dropped afterwards, so the tests
/// never touch the <c>wheel</c> database's own rows and can run again.
/// </summary>
public sealed class MigratedDatabaseFixture : IAsyncLifetime
{
    private readonly NpgsqlConnectionStringBuilder _server;

    public MigratedDatabaseFixture()
    {
        var connectionString = Environment.GetEnvironmentVariable("Database__ConnectionString");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Set Database__ConnectionString to a Postgres 17 server (docker compose up postgres) to run these tests.");
        }

        _server = new NpgsqlConnectionStringBuilder(connectionString);
        DatabaseName = $"wheel_it_{Guid.NewGuid():N}";
        ConnectionString = new NpgsqlConnectionStringBuilder(connectionString) { Database = DatabaseName }.ConnectionString;
    }

    public string DatabaseName { get; }

    public string ConnectionString { get; }

    /// <summary>A new context on the migrated database; each call is a fresh change tracker.</summary>
    public WheelDbContext NewContext() =>
        new(new DbContextOptionsBuilder<WheelDbContext>().UseWheelPostgres(ConnectionString).Options);

    public async Task InitializeAsync()
    {
        await using (var context = NewContext())
        {
            await context.Database.MigrateAsync();
        }
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var connection = new NpgsqlConnection(_server.ConnectionString);
        await connection.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{DatabaseName}\" WITH (FORCE)", connection);
        await drop.ExecuteNonQueryAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class MigratedDatabaseGroup : ICollectionFixture<MigratedDatabaseFixture>
{
    public const string Name = "Migrated database";
}
