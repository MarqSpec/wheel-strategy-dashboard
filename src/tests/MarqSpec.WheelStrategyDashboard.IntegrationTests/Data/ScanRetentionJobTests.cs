using System.Data.Common;
using MarqSpec.WheelStrategyDashboard.Api.Scanner;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;

/// <summary>
/// The scheduled purge against Postgres (D-6, FR-10). Each test has its own database. The clock is
/// <see cref="FakeTimeProvider"/>; the rows are real.
/// </summary>
[Trait("Deployment", "None")]
public sealed class ScanRetentionJobTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 7, 0, 0, TimeSpan.Zero);

    private readonly MigratedDatabaseFixture _database = new();

    public Task InitializeAsync() => _database.InitializeAsync();

    public Task DisposeAsync() => _database.DisposeAsync();

    // A run at the cutoff stays; one a second earlier goes. timestamptz keeps microseconds, so the gap is a second.
    // Moving the clock that same second takes the boundary row and leaves the one now exactly at the new cutoff.
    [Fact]
    public async Task PurgeOnceAsync_ShouldDeleteOnlyARunStartedBeforeTheCutoff_WhenTheClockIsAtTheBoundary()
    {
        var clock = new FakeTimeProvider(Now);
        var cutoff = new ScanRetentionOptions { CandidateDays = 730 }.CutoffFor(Now);
        var before = await SaveRunAsync(cutoff.AddSeconds(-1), "SYNBEF");
        var atCutoff = await SaveRunAsync(cutoff, "SYNAT");
        var after = await SaveRunAsync(cutoff.AddSeconds(1), "SYNAFT");

        await using var host = Host(clock, days: 730, batch: 100);
        (await host.Job.PurgeOnceAsync(CancellationToken.None)).Should().Be((1, 1));

        await using var read = _database.NewContext();
        (await read.ScanRuns.Select(r => r.Id).ToListAsync()).Should().BeEquivalentTo([atCutoff, after]);
        (await read.ScanCandidates.AnyAsync(c => c.ScanRunId == before)).Should().BeFalse();

        clock.Advance(TimeSpan.FromSeconds(1));
        (await host.Job.PurgeOnceAsync(CancellationToken.None)).Should().Be((1, 1));
        (await read.ScanRuns.Select(r => r.Id).ToListAsync()).Should().Equal(after);
    }

    [Fact]
    public async Task PurgeOnceAsync_ShouldDeleteNothing_WhenTheTableIsEmpty()
    {
        var clock = new FakeTimeProvider(Now);
        await using var host = Host(clock, days: 730, batch: 100);

        (await host.Job.PurgeOnceAsync(CancellationToken.None)).Should().Be((0, 0));
        (await host.Job.PurgeOnceAsync(CancellationToken.None)).Should().Be((0, 0));

        await using var read = _database.NewContext();
        (await read.ScanRuns.CountAsync()).Should().Be(0);
        (await read.ScanCandidates.CountAsync()).Should().Be(0);
        (await read.PutPaths.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task PurgeOnceAsync_ShouldDeleteNothing_WhenTheSameCutoffIsAppliedAgain()
    {
        var clock = new FakeTimeProvider(Now);
        var cutoff = new ScanRetentionOptions { CandidateDays = 10 }.CutoffFor(Now);
        await SaveRunAsync(cutoff.AddDays(-1), "SYNOLD");
        await using var host = Host(clock, days: 10, batch: 100);

        (await host.Job.PurgeOnceAsync(CancellationToken.None)).Should().Be((1, 1));
        (await host.Job.PurgeOnceAsync(CancellationToken.None)).Should().Be((0, 0));

        await using var read = _database.NewContext();
        (await read.ScanRuns.CountAsync()).Should().Be(0);
    }

    // FR-10: an open cycle and a void one both keep their candidate, and History keeps the put path that candidate shows.
    [Fact]
    public async Task PurgeOnceAsync_ShouldKeepCandidatesACycleLinksAndThePathsTheyShow_WhenTheRunIsExpired()
    {
        var clock = new FakeTimeProvider(Now);
        var cutoff = new ScanRetentionOptions { CandidateDays = 30 }.CutoffFor(Now);
        var run = Seed.ScanRun(Seed.RuleSet(), cutoff.AddDays(-2));
        var linked = Seed.Candidate("SYNKEEP");
        var voided = Seed.Candidate("SYNVOID");
        var gone = Seed.Candidate("SYNGONE");
        run.Candidates.Add(linked);
        run.Candidates.Add(voided);
        run.Candidates.Add(gone);
        await SaveAsync(run);
        await SaveAsync(new WheelCycle
        {
            Underlying = linked.Underlying,
            OpenedAt = Now,
            SavedRuleSetId = run.SavedRuleSetId,
            ScanCandidateId = linked.Id,
        });
        await SaveAsync(new WheelCycle
        {
            Underlying = voided.Underlying,
            OpenedAt = Now,
            SavedRuleSetId = run.SavedRuleSetId,
            ScanCandidateId = voided.Id,
            VoidedAt = Now,
            VoidReason = "recorded by mistake",
        });
        await SaveAsync(Seed.Path(linked));
        await SaveAsync(Seed.Path(voided));
        await SaveAsync(Seed.Path(gone));

        await using var host = Host(clock, days: 30, batch: 1);
        (await host.Job.PurgeOnceAsync(CancellationToken.None)).Should().Be((1, 0));
        (await host.Job.PurgeOnceAsync(CancellationToken.None)).Should().Be((0, 0));

        await using var read = _database.NewContext();
        (await read.ScanCandidates.Select(c => c.Underlying).ToListAsync()).Should().BeEquivalentTo("SYNKEEP", "SYNVOID");
        (await read.ScanRuns.CountAsync()).Should().Be(1);
        (await read.PutPaths.Select(p => p.Underlying).ToListAsync()).Should().BeEquivalentTo("SYNKEEP", "SYNVOID");
        (await read.WheelCycles.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task PurgeOneBatchAsync_ShouldDeleteOnlyOneCandidate_WhenMoreAreExpired()
    {
        var cutoff = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var run = Seed.ScanRun(Seed.RuleSet(), cutoff.AddDays(-1));
        run.Candidates.Add(Seed.Candidate("SYNA"));
        run.Candidates.Add(Seed.Candidate("SYNB"));
        run.Candidates.Add(Seed.Candidate("SYNC"));
        await SaveAsync(run);

        await using var purge = _database.NewContext();
        (await purge.PurgeOneBatchAsync(cutoff, 1, CancellationToken.None)).Should().Be((1, 0, 0));
        (await purge.ScanCandidates.CountAsync(c => c.ScanRunId == run.Id)).Should().Be(2);
        (await purge.ScanRuns.AnyAsync(r => r.Id == run.Id)).Should().BeTrue();

        (await purge.PurgeScansStartedBeforeAsync(cutoff, 1, CancellationToken.None)).Should().Be((2, 1));
        (await purge.PurgeScansStartedBeforeAsync(cutoff, 1, CancellationToken.None)).Should().Be((0, 0));
        (await purge.ScanRuns.AnyAsync(r => r.Id == run.Id)).Should().BeFalse();
    }

    // Three expired candidates and a batch of one: each candidate is its own delete, then the empty run.
    // Ignoring batchSize deletes the three candidates in one statement, so the delete count is 2, not 4.
    [Fact]
    public async Task PurgeAsync_ShouldDeleteOneBatchAtATime_WhenTheBatchIsOne()
    {
        var cutoff = new DateTimeOffset(2001, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var run = Seed.ScanRun(Seed.RuleSet(), cutoff.AddDays(-1));
        run.Candidates.Add(Seed.Candidate("SYNA"));
        run.Candidates.Add(Seed.Candidate("SYNB"));
        run.Candidates.Add(Seed.Candidate("SYNC"));
        await SaveAsync(run);

        var deletes = new DeleteCounter();
        var options = new DbContextOptionsBuilder<WheelDbContext>()
            .UseWheelPostgres(_database.ConnectionString)
            .AddInterceptors(deletes)
            .Options;
        await using var db = new WheelDbContext(options);
        var deleted = await new ScanRetentionPurge(db).PurgeAsync(cutoff, batchSize: 1, CancellationToken.None);

        deleted.Should().Be((3, 1));
        deletes.Count.Should().Be(4);
        (await db.ScanRuns.AnyAsync(r => r.Id == run.Id)).Should().BeFalse();
    }

    private Hosted Host(FakeTimeProvider clock, int days, int batch)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWheelData(_ => _database.ConnectionString);
        services.AddScoped<IScanRetentionPurge, ScanRetentionPurge>();
        var provider = services.BuildServiceProvider();
        var job = new ScanRetentionJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new ScanRetentionOptions { CandidateDays = days }),
            Options.Create(new ScanRetentionJobOptions { PurgeEnabled = true, PurgeIntervalHours = 24, PurgeBatch = batch }),
            clock,
            NullLogger<ScanRetentionJob>.Instance);
        return new Hosted(provider, job);
    }

    private async Task<long> SaveRunAsync(DateTimeOffset startedAt, string underlying)
    {
        var run = Seed.ScanRun(Seed.RuleSet(), startedAt);
        run.Candidates.Add(Seed.Candidate(underlying));
        await SaveAsync(run);
        return run.Id;
    }

    private async Task SaveAsync(object entity)
    {
        await using var write = _database.NewContext();
        write.Add(entity);
        await write.SaveChangesAsync();
    }

    private sealed class DeleteCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class Hosted(ServiceProvider provider, ScanRetentionJob job) : IAsyncDisposable
    {
        public ScanRetentionJob Job { get; } = job;

        public async ValueTask DisposeAsync() => await provider.DisposeAsync();
    }
}
