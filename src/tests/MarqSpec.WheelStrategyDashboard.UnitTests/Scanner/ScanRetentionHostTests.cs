using MarqSpec.WheelStrategyDashboard.Api.Scanner;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Scanner;

/// <summary>
/// The composition in <c>Program.cs</c>: the purge job and its store registration exist only there.
/// </summary>
public sealed class ScanRetentionHostTests
{
    private static readonly string OwnerKey = SyntheticKeys.Of("owner-key", "abcdef012");

    [Fact]
    public void Host_ShouldRegisterThePurgeJobAndTheScopedPurge_WhenTheApiStarts()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ApiKeys:Keys:0:Name", "owner");
            builder.UseSetting("ApiKeys:Keys:0:Key", OwnerKey);
            builder.UseSetting("ApiKeys:Keys:0:Group", "Owner");
            builder.UseSetting("Database:ConnectionString", "Host=127.0.0.1;Port=1;Database=none;Username=none;Timeout=1");
            builder.UseSetting("ScanRetention:PurgeEnabled", "false");
            builder.UseSetting("Scanner:ScheduleEnabled", "false");
            builder.UseSetting("History:ReadEnabled", "false");
        });

        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IScanRetentionPurge>().Should().BeOfType<ScanRetentionPurge>();
        factory.Services.GetServices<IHostedService>().Should().ContainSingle(service => service is ScanRetentionJob);

        using var again = factory.Services.CreateScope();
        again.ServiceProvider.GetRequiredService<IScanRetentionPurge>()
            .Should().NotBeSameAs(scope.ServiceProvider.GetRequiredService<IScanRetentionPurge>());
    }
}
