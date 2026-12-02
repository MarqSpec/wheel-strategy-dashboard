using MarqSpec.WheelStrategyDashboard.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;

/// <summary>Scan retention against real rows (D-6, FR-10). Each test uses its own rule set, so runs stay apart.</summary>
[Collection(MigratedDatabaseGroup.Name)]
[Trait("Deployment", "None")]
public sealed class ScanRetentionTests(MigratedDatabaseFixture database)
{
    // Far enough back that no other test's run, all started at Seed.Now, is ever before it.
    private static readonly DateTimeOffset Cutoff = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PurgeScansStartedBeforeAsync_ShouldDeleteTheRunAndItsCandidates_WhenTheRunIsExpired()
    {
        var expired = Seed.ScanRun(Seed.RuleSet(), Cutoff.AddTicks(-1));
        expired.Candidates.Add(Seed.Candidate("SYNA"));
        expired.Candidates.Add(Seed.Candidate("SYNB"));
        await SaveAsync(expired);

        await using var purge = database.NewContext();
        var deleted = await purge.PurgeScansStartedBeforeAsync(Cutoff, CancellationToken.None);

        deleted.Should().Be((2, 1));
        (await purge.ScanRuns.AnyAsync(r => r.Id == expired.Id)).Should().BeFalse();
        (await purge.ScanCandidates.AnyAsync(c => c.ScanRunId == expired.Id)).Should().BeFalse();
    }

    // The boundary: a run that started exactly at the cutoff is still inside the retention period.
    [Fact]
    public async Task PurgeScansStartedBeforeAsync_ShouldKeepTheRun_WhenItStartedAtTheCutoff()
    {
        var kept = Seed.ScanRun(Seed.RuleSet(), Cutoff);
        kept.Candidates.Add(Seed.Candidate());
        await SaveAsync(kept);

        await using var purge = database.NewContext();
        await purge.PurgeScansStartedBeforeAsync(Cutoff, CancellationToken.None);

        (await purge.ScanCandidates.CountAsync(c => c.ScanRunId == kept.Id)).Should().Be(1);

        await purge.ScanRuns.Where(r => r.Id == kept.Id).ExecuteDeleteAsync();
    }

    // FR-10: a candidate a cycle is linked to survives, and so does its run; its unlinked sibling does not.
    [Fact]
    public async Task PurgeScansStartedBeforeAsync_ShouldKeepALinkedCandidateAndItsRun_WhenTheRunIsExpired()
    {
        var expired = Seed.ScanRun(Seed.RuleSet(), Cutoff.AddDays(-1));
        var linked = Seed.Candidate("SYNA");
        expired.Candidates.Add(linked);
        expired.Candidates.Add(Seed.Candidate("SYNB"));
        await SaveAsync(expired);
        await SaveAsync(new WheelCycle
        {
            Underlying = linked.Underlying,
            OpenedAt = Seed.Now,
            SavedRuleSetId = expired.SavedRuleSetId,
            ScanCandidateId = linked.Id,
        });

        await using var purge = database.NewContext();
        var deleted = await purge.PurgeScansStartedBeforeAsync(Cutoff, CancellationToken.None);

        deleted.Should().Be((1, 0));
        (await purge.ScanCandidates.Where(c => c.ScanRunId == expired.Id).Select(c => c.Id).ToListAsync())
            .Should().Equal(linked.Id);
    }

    // a put's path goes once no stored candidate shows that put; one a kept candidate shows stays.
    [Fact]
    public async Task PurgeScansStartedBeforeAsync_ShouldDeleteAPutPathNoCandidateShows_AndKeepOneAKeptCandidateShows()
    {
        var expired = Seed.ScanRun(Seed.RuleSet(), Cutoff.AddDays(-1));
        var gone = Seed.Candidate("SYNPGONE");
        expired.Candidates.Add(gone);
        await SaveAsync(expired);
        var kept = Seed.ScanRun(Seed.RuleSet(), Cutoff);
        var shown = Seed.Candidate("SYNPKEPT");
        kept.Candidates.Add(shown);
        await SaveAsync(kept);
        await SaveAsync(Seed.Path(gone));
        await SaveAsync(Seed.Path(shown));

        await using var purge = database.NewContext();
        await purge.PurgeScansStartedBeforeAsync(Cutoff, CancellationToken.None);

        (await purge.PutPaths.Where(p => p.Underlying == "SYNPGONE" || p.Underlying == "SYNPKEPT").Select(p => p.Underlying).ToListAsync())
            .Should().Equal("SYNPKEPT");

        await purge.ScanRuns.Where(r => r.Id == kept.Id).ExecuteDeleteAsync();
        await purge.PutPaths.Where(p => p.Underlying == "SYNPKEPT").ExecuteDeleteAsync();
    }

    private async Task SaveAsync(object entity)
    {
        await using var write = database.NewContext();
        write.Add(entity);
        await write.SaveChangesAsync();
    }
}
