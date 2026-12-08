using System.Text.Json.Nodes;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;

/// <summary>
/// Each entity written through one context and read back through another, so every value comes from Postgres
/// rather than the change tracker (FR-5, NFR-4). jsonb normalises a document's layout, so JSON columns are
/// compared as JSON.
/// </summary>
[Collection(MigratedDatabaseGroup.Name)]
[Trait("Deployment", "None")]
public sealed class RoundTripTests(MigratedDatabaseFixture database)
{
    [Fact]
    public async Task SavedRuleSet_ShouldRoundTripEveryRule_WhenSaved()
    {
        var saved = Seed.RuleSet();
        await SaveAsync(saved);

        await using var read = database.NewContext();
        var loaded = await read.SavedRuleSets.SingleAsync(r => r.Id == saved.Id);

        loaded.Should().BeEquivalentTo(saved);
    }

    // D-11: the columns hold the rules as the domain states them, each in its own column. Read with SQL, not EF
    // Core, so a mapping that swaps two columns or rescales a value on the way in and back out cannot hide.
    [Fact]
    public async Task SavedRuleSet_ShouldStoreEachRuleInItsOwnColumnAsStated_WhenSaved()
    {
        var saved = Seed.RuleSet();
        await SaveAsync(saved);

        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var select = new NpgsqlCommand(
            """
            SELECT "MinDaysToExpiry", "MaxDaysToExpiry", "MinDelta", "MaxDelta", "MinOpenInterest",
                   "MaxSpreadPercent", "ProfitTakePercent", "RollAtDaysToExpiry", "RollWhenStrikeTested",
                   "StopLossMultiple"
            FROM "SavedRuleSet" WHERE "Id" = @id
            """, connection);
        select.Parameters.AddWithValue("id", saved.Id);
        await using var row = await select.ExecuteReaderAsync();
        (await row.ReadAsync()).Should().BeTrue();

        var stored = new Dictionary<string, object>();
        for (var i = 0; i < row.FieldCount; i++)
        {
            stored[row.GetName(i)] = row.GetValue(i);
        }

        stored.Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["MinDaysToExpiry"] = 28,
            ["MaxDaysToExpiry"] = 42,
            ["MinDelta"] = 0.18m,
            ["MaxDelta"] = 0.27m,
            ["MinOpenInterest"] = 250,
            ["MaxSpreadPercent"] = 7.5m,
            ["ProfitTakePercent"] = 55m,
            ["RollAtDaysToExpiry"] = 14,
            ["RollWhenStrikeTested"] = false,
            ["StopLossMultiple"] = 2.5m,
        });
    }

    // D-6: every candidate comes back with exactly the inputs it was shown with, to the sixth decimal.
    [Fact]
    public async Task ScanRun_ShouldRoundTripItsCandidatesWithTheirInputs_WhenSaved()
    {
        var run = Seed.ScanRun(Seed.RuleSet(), Seed.Now);
        run.Candidates.Add(Seed.Candidate("SYNA"));
        run.Candidates.Add(Seed.Candidate("SYNB"));
        await SaveAsync(run);

        await using var read = database.NewContext();
        var loaded = await read.ScanRuns.Include(r => r.Candidates).SingleAsync(r => r.Id == run.Id);

        loaded.Should().BeEquivalentTo(run, o => o
            .Excluding(r => r.SavedRuleSet)
            .Excluding(r => r.FilterJson)
            .For(r => r.Candidates).Exclude(c => c.ScanRun));
        ShouldBeSameJson(loaded.FilterJson, run.FilterJson);
    }

    // FR-17: a value the vendor did not give is stored as null and read back as null, never zero.
    [Fact]
    public async Task ScanCandidate_ShouldReadBackNull_WhenTheVendorGaveNoDeltaOrOpenInterest()
    {
        var run = Seed.ScanRun(Seed.RuleSet(), Seed.Now);
        run.Candidates.Add(Seed.Candidate(delta: null, openInterest: null));
        await SaveAsync(run);

        await using var read = database.NewContext();
        var loaded = await read.ScanCandidates.SingleAsync(c => c.ScanRunId == run.Id);

        loaded.Delta.Should().BeNull();
        loaded.OpenInterest.Should().BeNull();
    }

    // A roll that changes strike and expiry, an assignment of the rolled put, then a covered call (FR-8.1).
    [Fact]
    public async Task WheelCycle_ShouldRoundTripItsLegsAndTheirLinks_WhenSaved()
    {
        var run = Seed.ScanRun(Seed.RuleSet(), Seed.Now);
        var candidate = Seed.Candidate();
        run.Candidates.Add(candidate);
        await SaveAsync(run);

        var put = Leg(LegKind.SellCashSecuredPut, 45m, new DateOnly(2027, 1, 15), OptionRight.Put, 0.875m, Seed.Now);
        var cycle = new WheelCycle
        {
            Underlying = "SYNA",
            OpenedAt = Seed.Now,
            SavedRuleSetId = run.SavedRuleSetId,
            ScanCandidateId = candidate.Id,
        };
        cycle.Legs.Add(put);
        await SaveAsync(cycle);

        var roll = Leg(LegKind.Roll, 42.5m, new DateOnly(2027, 2, 19), OptionRight.Put, 0.95m, Seed.Now.AddDays(20), put.Id, buyBack: 1.07m);
        await AddLegAsync(cycle.Id, roll);
        await AddLegAsync(cycle.Id, Leg(LegKind.Assignment, 42.5m, new DateOnly(2027, 2, 19), OptionRight.Put, 0m, Seed.Now.AddDays(51), roll.Id));
        await AddLegAsync(cycle.Id, Leg(LegKind.SellCoveredCall, 47m, new DateOnly(2027, 3, 19), OptionRight.Call, 0.64m, Seed.Now.AddDays(52)));

        await using var read = database.NewContext();
        var loaded = await read.WheelCycles.Include(w => w.Legs).SingleAsync(w => w.Id == cycle.Id);

        loaded.ScanCandidateId.Should().Be(candidate.Id);
        loaded.Legs.Should().HaveCount(4);
        var loadedRoll = loaded.Legs.Single(l => l.Kind == LegKind.Roll);
        loadedRoll.Should().BeEquivalentTo(roll, o => o.Excluding(l => l.WheelCycle).Excluding(l => l.ReplacesLeg));
        loadedRoll.ReplacesLegId.Should().Be(put.Id);
        loaded.Legs.Single(l => l.Kind == LegKind.Assignment).ReplacesLegId.Should().Be(roll.Id);
    }

    [Fact]
    public async Task BacktestRun_ShouldRoundTripItsInputsAndCycles_WhenSaved()
    {
        var run = new BacktestRun
        {
            StartedAt = Seed.Now,
            CompletedAt = Seed.Now.AddSeconds(42),
            Status = RunStatus.Complete,
            SavedRuleSet = Seed.RuleSet(),
            Tickers = ["SYNA", "SYNB"],
            FromDate = new DateOnly(2025, 1, 2),
            ToDate = new DateOnly(2025, 12, 31),
            StartingCash = 25_000m,
            FillModelJson = """{"spreadFraction": 0.25, "commissionPerContract": 0.65}""",
            RulesJson = """{"entry": {"minDaysToExpiry": 30}, "cutoffs": {"profitTakePercent": 50}}""",
            DataSettingsJson = """{"riskFreeRate": 0.04, "spreadPercent": 5, "strikeBandPercent": 30}""",
            Freshness = DataFreshness.Simulated,
            EndingEquity = 25_212.35m,
            TotalReturn = 0.008494m,
            AnnualizedReturn = 0.008541m,
            MaxDrawdown = 0.0125m,
            AssignmentCount = 0,
            CalledAwayCount = 0,
            ClosedCycleCount = 1,
            TradingDays = 250,
            EquityJson = """[{"date": "2025-01-02", "equity": 25000}]""",
            DataFromDate = new DateOnly(2025, 1, 2),
            DataToDate = new DateOnly(2025, 12, 30),
            AssumptionsJson = """["no early assignment", "dividends credited while shares are held"]""",
        };
        run.Cycles.Add(new BacktestCycle
        {
            Underlying = "SYNA",
            OpenedOn = new DateOnly(2025, 1, 2),
            ClosedOn = new DateOnly(2025, 3, 21),
            Collateral = 4_500m,
            PremiumCollected = 212.35m,
            Dividends = 0m,
            RealizedPnl = 212.35m,
            RealizedReturn = 0.047189m,
            LegsJson = """[{"kind": "SellCashSecuredPut", "outcome": "Expiry"}]""",
        });
        await SaveAsync(run);

        await using var read = database.NewContext();
        var loaded = await read.BacktestRuns.Include(r => r.Cycles).SingleAsync(r => r.Id == run.Id);

        loaded.Should().BeEquivalentTo(run, o => o
            .Excluding(r => r.SavedRuleSet)
            .Excluding(r => r.FillModelJson)
            .Excluding(r => r.AssumptionsJson)
            .Excluding(r => r.RulesJson)
            .Excluding(r => r.DataSettingsJson)
            .Excluding(r => r.EquityJson)
            .For(r => r.Cycles).Exclude(c => c.BacktestRun)
            .For(r => r.Cycles).Exclude(c => c.LegsJson));
        ShouldBeSameJson(loaded.FillModelJson, run.FillModelJson);
        ShouldBeSameJson(loaded.AssumptionsJson, run.AssumptionsJson);
        ShouldBeSameJson(loaded.RulesJson, run.RulesJson);
        ShouldBeSameJson(loaded.DataSettingsJson, run.DataSettingsJson);
        ShouldBeSameJson(loaded.EquityJson!, run.EquityJson);
        ShouldBeSameJson(loaded.Cycles.Single().LegsJson, run.Cycles.Single().LegsJson);
    }

    private static Leg Leg(
        LegKind kind, decimal strike, DateOnly expiry, OptionRight right, decimal premium, DateTimeOffset filledAt,
        long? replaces = null, decimal buyBack = 0m) => new()
        {
            Kind = kind,
            Underlying = "SYNA",
            Strike = strike,
            Expiry = expiry,
            Right = right,
            Contracts = 1,
            PremiumPerShare = premium,
            BuyBackPerShare = buyBack,
            Fees = 0.65m,
            FilledAt = filledAt,
            ReplacesLegId = replaces,
        };

    private static void ShouldBeSameJson(string actual, string expected) =>
        JsonNode.DeepEquals(JsonNode.Parse(actual), JsonNode.Parse(expected))
            .Should().BeTrue($"{actual} should be the same JSON as {expected}");

    private async Task AddLegAsync(long cycleId, Leg leg)
    {
        await using var write = database.NewContext();
        var cycle = await write.WheelCycles.SingleAsync(w => w.Id == cycleId);
        cycle.Legs.Add(leg);
        await write.SaveChangesAsync();
    }

    private async Task SaveAsync(object entity)
    {
        await using var write = database.NewContext();
        write.Add(entity);
        await write.SaveChangesAsync();
    }
}
