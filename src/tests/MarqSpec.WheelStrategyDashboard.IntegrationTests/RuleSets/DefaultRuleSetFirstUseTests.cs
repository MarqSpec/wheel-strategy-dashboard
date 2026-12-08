using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.RuleSets;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;
using MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;
using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.RuleSets;

// reference: REQUIREMENTS.md FR-26; D-30;
// The Default rule set's first use, each test on a database of its own, migrated fresh, so the Default has never
// been saved when it starts. The shared database's Default is saved by whichever test reaches it first.
[Trait("Deployment", "None")]
public sealed class DefaultRuleSetFirstUseTests
{
    private static readonly DateTimeOffset Opened = new(2026, 3, 2, 15, 0, 0, TimeSpan.Zero);
    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 3, 10, 15, 0, 0, TimeSpan.Zero));

    private static async Task OnAFreshDatabaseAsync(Func<MigratedDatabaseFixture, Task> act)
    {
        var database = new MigratedDatabaseFixture();
        await database.InitializeAsync();
        try
        {
            await act(database);
        }
        finally
        {
            await database.DisposeAsync();
        }
    }

    private static async Task<CycleView> OpenAsync(MigratedDatabaseFixture database, string ticker)
    {
        await using var db = database.NewContext();
        return await new WheelCycleService(db, new StubPrices(), Clock).OpenAsync(
            new OpenCycleRequest(ticker, null, null,
                new LegInput(LegKind.SellCashSecuredPut, Opened, 0.65m, 1, 110m, new DateOnly(2026, 3, 20), 2.10m)),
            CancellationToken.None);
    }

    private static async Task<List<SavedRuleSet>> DefaultsAsync(MigratedDatabaseFixture database)
    {
        await using var db = database.NewContext();
        return await db.SavedRuleSets.AsNoTracking().Where(r => r.Name == DefaultRuleSet.Name).ToListAsync();
    }

    [Fact]
    public Task FirstUse_ShouldSaveOneDefault_WhenManyCyclesWithNoRuleSetOpenAtOnce() => OnAFreshDatabaseAsync(async database =>
    {
        var cycles = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => OpenAsync(database, $"FU{i:D2}")));

        var defaults = await DefaultsAsync(database);
        defaults.Should().ContainSingle("concurrent first uses wait for the one that saves it");
        cycles.Select(c => c.RuleSet.Id).Should().AllBeEquivalentTo(defaults[0].Id);
        var later = await OpenAsync(database, "LATER");
        later.RuleSet.Id.Should().Be(defaults[0].Id, "a later default use reads the one Default");
    });

    [Fact]
    public Task FirstUse_ShouldWaitForTheRuleSetLock_WhenAnotherWriteHoldsIt() => OnAFreshDatabaseAsync(async database =>
    {
        await using var holder = database.NewContext();
        await using var transaction = await holder.Database.BeginTransactionAsync();
        await RuleSetLock.TakeAsync(holder, CancellationToken.None);

        var pending = OpenAsync(database, "WAIT");
        var finished = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(1)));
        finished.Should().NotBeSameAs(pending, "the first use saves the Default only under the rule-set lock");
        await transaction.CommitAsync();

        var cycle = await pending.WaitAsync(TimeSpan.FromSeconds(30));
        (await DefaultsAsync(database)).Should().ContainSingle().Which.Id.Should().Be(cycle.RuleSet.Id);
    });

    [Fact]
    public Task FirstUse_ShouldSaveItsOwnDefault_WhenAUserTriedToTakeTheNameFirst() => OnAFreshDatabaseAsync(async database =>
    {
        await using (var db = database.NewContext())
        {
            var refused = await ((Func<Task>)(() => new RuleSetService(db, Clock).CreateAsync(
                new RuleSetInput("default", RuleSet.Default), CancellationToken.None))).Should().ThrowAsync<RuleSetException>();
            refused.Which.Errors.Should().ContainKey("name").WhoseValue.Should().Equal(RuleSetService.ReservedName);
        }

        var cycle = await OpenAsync(database, "DFLT");

        cycle.RuleSet.Name.Should().Be(DefaultRuleSet.Name);
        (await DefaultsAsync(database)).Should().ContainSingle().Which.Rules.Should().Be(RuleSet.Default);
    });

    [Fact]
    public Task Edit_ShouldSaveTheDefaultsNextVersion_WhenItKeepsItsName() => OnAFreshDatabaseAsync(async database =>
    {
        var first = await OpenAsync(database, "DFLT");
        var edited = RuleSet.Default with { Cutoffs = RuleSet.Default.Cutoffs with { ProfitTakePercent = 40m } };

        await using var db = database.NewContext();
        var next = await new RuleSetService(db, Clock).EditAsync(
            first.RuleSet.Id, new RuleSetInput(DefaultRuleSet.Name, edited), CancellationToken.None);

        next.Should().BeEquivalentTo(new { Version = 2, Name = DefaultRuleSet.Name, Rules = edited });
        (await OpenAsync(database, "NEXT")).RuleSet.Id.Should().Be(next.Id, "the next default use takes the edited version");
    });

    private sealed class StubPrices : ICyclePrices
    {
        public Task<CyclePrices> GetAsync(CyclePriceRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(CyclePrices.None);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
