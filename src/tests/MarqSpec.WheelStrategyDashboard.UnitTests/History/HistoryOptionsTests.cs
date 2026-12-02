using System.ComponentModel.DataAnnotations;
using MarqSpec.WheelStrategyDashboard.Api.History;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.History;

// reference: REQUIREMENTS.md FR-12, NFR-3;
public sealed class HistoryOptionsTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    public void Validate_ShouldAcceptFollowingDays_WhenTheyAreInRange(int days)
    {
        Errors(new HistoryOptions { FollowingDays = days }).Should().BeEmpty();
    }

    // A put's path runs 16 calendar days past expiry, about 10 trading days, so a longer window would read past its end.
    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void Validate_ShouldRefuseFollowingDays_WhenTheyAreOutOfRange(int days)
    {
        Errors(new HistoryOptions { FollowingDays = days })
            .Should().ContainSingle(e => e.MemberNames.Contains(nameof(HistoryOptions.FollowingDays)));
    }

    // History__ReadEnabled=false: the job reads nothing, not even once.
    [Fact]
    public async Task PutPathJob_ShouldReadNothing_WhenReadingIsOff()
    {
        var scopes = new CountingScopes();
        using var job = new PutPathJob(
            scopes, Options.Create(new HistoryOptions { ReadEnabled = false }), TimeProvider.System, NullLogger<PutPathJob>.Instance);

        await job.StartAsync(CancellationToken.None);
        await job.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        await job.StopAsync(CancellationToken.None);

        scopes.Created.Should().Be(0);
    }

    private static List<ValidationResult> Errors(HistoryOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);
        return results;
    }

    // Counts the scopes asked for; a pass of the job asks for one before it reads.
    private sealed class CountingScopes : IServiceScopeFactory
    {
        public int Created { get; private set; }

        public IServiceScope CreateScope()
        {
            Created++;
            return new ServiceCollection().BuildServiceProvider().CreateScope();
        }
    }
}
