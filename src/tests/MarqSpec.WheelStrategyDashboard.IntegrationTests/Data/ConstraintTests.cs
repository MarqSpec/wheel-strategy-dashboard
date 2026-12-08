using MarqSpec.WheelStrategyDashboard.Core.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;

/// <summary>What the database refuses, so a bad row never lands quietly.</summary>
[Collection(MigratedDatabaseGroup.Name)]
[Trait("Deployment", "None")]
public sealed class ConstraintTests(MigratedDatabaseFixture database)
{
    // NFR-4: times are UTC. A local offset would be silently shifted by a lenient driver; Npgsql refuses it.
    [Fact]
    public async Task SaveChanges_ShouldRefuse_WhenATimeIsNotUtc()
    {
        var rules = Seed.RuleSet();
        var run = Seed.ScanRun(rules, new DateTimeOffset(2026, 11, 30, 9, 30, 0, TimeSpan.FromHours(-6)));
        await using var write = database.NewContext();
        write.Add(run);

        var save = () => write.SaveChangesAsync();

        await save.Should().ThrowAsync<Exception>()
            .Where(e => e.ToString().Contains("UTC", StringComparison.Ordinal));
    }

    // D-30: one row per version of a set; a second row for the same set and version is refused.
    [Fact]
    public async Task SaveChanges_ShouldRefuse_WhenARuleSetVersionIsTaken()
    {
        long setId;
        await using (var first = database.NewContext())
        {
            var saved = Seed.RuleSet();
            first.Add(saved);
            await first.SaveChangesAsync();
            setId = saved.SetId;
        }

        await using var second = database.NewContext();
        var copy = Seed.RuleSet();
        second.Add(new SavedRuleSet { SetId = setId, Version = 1, Name = copy.Name, Rules = copy.Rules, CreatedAt = copy.CreatedAt });
        var save = () => second.SaveChangesAsync();

        (await save.Should().ThrowAsync<DbUpdateException>())
            .WithInnerException<PostgresException>().Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
    }

    [Fact]
    public async Task SaveChanges_ShouldRefuse_WhenARuleSetVersionIsBelowOne()
    {
        await using var db = database.NewContext();
        var copy = Seed.RuleSet();
        db.Add(new SavedRuleSet { Version = 0, Name = copy.Name, Rules = copy.Rules, CreatedAt = copy.CreatedAt });
        var save = () => db.SaveChangesAsync();

        (await save.Should().ThrowAsync<DbUpdateException>())
            .WithInnerException<PostgresException>().Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
    }

    // FR-10: the candidate a cycle was opened from cannot be deleted from under the link.
    [Fact]
    public async Task Delete_ShouldRefuse_WhenAWheelCycleIsLinkedToTheScanCandidate()
    {
        var run = Seed.ScanRun(Seed.RuleSet(), Seed.Now);
        var candidate = Seed.Candidate();
        run.Candidates.Add(candidate);
        await using (var write = database.NewContext())
        {
            write.Add(run);
            await write.SaveChangesAsync();
            write.Add(new WheelCycle
            {
                Underlying = candidate.Underlying,
                OpenedAt = Seed.Now,
                SavedRuleSetId = run.SavedRuleSetId,
                ScanCandidateId = candidate.Id,
            });
            await write.SaveChangesAsync();
        }

        await using var delete = database.NewContext();
        var remove = () => delete.ScanCandidates.Where(c => c.Id == candidate.Id).ExecuteDeleteAsync();

        (await remove.Should().ThrowAsync<PostgresException>())
            .Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
    }

    // FR-5, D-6: every scan is kept; only the retention purge removes one. Deleting the rule set a scan ran
    // under is refused, so it never takes that scan's history with it.
    [Fact]
    public async Task Delete_ShouldRefuseAndKeepTheScanHistory_WhenAScanRunUsesTheRuleSet()
    {
        var rules = Seed.RuleSet();
        var run = Seed.ScanRun(rules, Seed.Now);
        run.Candidates.Add(Seed.Candidate());
        await using (var write = database.NewContext())
        {
            write.Add(run);
            await write.SaveChangesAsync();
        }

        await using (var delete = database.NewContext())
        {
            var remove = () => delete.SavedRuleSets.Where(r => r.Id == rules.Id).ExecuteDeleteAsync();

            (await remove.Should().ThrowAsync<PostgresException>())
                .Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
        }

        await using var read = database.NewContext();
        (await read.SavedRuleSets.CountAsync(r => r.Id == rules.Id)).Should().Be(1);
        (await read.ScanRuns.CountAsync(r => r.Id == run.Id)).Should().Be(1);
        (await read.ScanCandidates.CountAsync(c => c.ScanRunId == run.Id)).Should().Be(1);
    }
}
