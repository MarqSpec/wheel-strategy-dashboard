using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Rules;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Data;

/// <summary>Synthetic rows for the round-trip tests. Every ticker and figure is made up.</summary>
internal static class Seed
{
    public static readonly DateTimeOffset Now = new(2026, 11, 30, 15, 30, 0, TimeSpan.Zero);

    public static SavedRuleSet RuleSet(string? name = null) => new()
    {
        Name = name ?? $"rules-{Guid.NewGuid():N}",
        Rules = new RuleSet
        {
            Entry = new EntryRules
            {
                MinDaysToExpiry = 28,
                MaxDaysToExpiry = 42,
                MinDelta = 0.18m,
                MaxDelta = 0.27m,
                MinOpenInterest = 250,
                MaxSpreadPercent = 7.5m,
            },
            Cutoffs = new Cutoffs
            {
                ProfitTakePercent = 55m,
                RollAtDaysToExpiry = 14,
                RollWhenStrikeTested = false,
                StopLossMultiple = 2.5m,
            },
        },
        CreatedAt = Now,
    };

    public static ScanRun ScanRun(SavedRuleSet rules, DateTimeOffset startedAt) => new()
    {
        StartedAt = startedAt,
        CompletedAt = startedAt.AddMinutes(2),
        Status = RunStatus.Complete,
        Trigger = ScanTrigger.Scheduled,
        CashBudget = 25_000m,
        FilterJson = """{"version": 1, "maxPrice": 100}""",
        SavedRuleSet = rules,
    };

    public static ScanCandidate Candidate(
        string underlying = "SYNA", decimal? delta = -0.245678m, int? openInterest = 1_250) => new()
        {
            Underlying = underlying,
            UnderlyingPrice = 48.1234m,
            Strike = 45m,
            Expiry = new DateOnly(2027, 1, 15),
            Dte = 46,
            Delta = delta,
            PremiumPerShare = 0.875m,
            SpreadPercent = 5.714286m,
            OpenInterest = openInterest,
            Collateral = 4_500m,
            ProjectedAnnualizedReturn = 0.154286m,
            Freshness = DataFreshness.Simulated,
            QuotedAt = Now.AddMinutes(-1),
        };

    public static PutPath Path(ScanCandidate candidate) => new()
    {
        Underlying = candidate.Underlying,
        Strike = candidate.Strike,
        Expiry = candidate.Expiry,
        FirstDate = DateOnly.FromDateTime(candidate.QuotedAt.UtcDateTime),
        LastDate = candidate.Expiry.AddDays(16),
        Freshness = DataFreshness.Simulated,
        ReadAt = Now,
        Reads = 1,
        DayCount = 1,
        DaysJson = """[{"date":"2026-11-30","close":48.12,"optionClose":0.88}]""",
    };
}
