using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>
/// Lets <c>dotnet ef</c> build the context from Core alone. Adding a migration opens no connection; commands
/// that do read <c>Database__ConnectionString</c>.
/// </summary>
internal sealed class WheelDbContextDesignTimeFactory : IDesignTimeDbContextFactory<WheelDbContext>
{
    public WheelDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("Database__ConnectionString")
            ?? "Host=localhost;Database=wheel";

        return new WheelDbContext(new DbContextOptionsBuilder<WheelDbContext>()
            .UseWheelPostgres(connectionString)
            .Options);
    }
}
