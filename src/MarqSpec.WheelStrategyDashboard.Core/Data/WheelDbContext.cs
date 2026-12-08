using MarqSpec.WheelStrategyDashboard.Core.Wheel;
using Microsoft.EntityFrameworkCore;

namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>
/// The product's Postgres store (ARCHITECTURE.md D-9): scans, rule sets, Wheel cycles and backtests. The model is
/// configured with the Fluent API, one <see cref="IEntityTypeConfiguration{TEntity}"/> per entity.
/// </summary>
public sealed class WheelDbContext(DbContextOptions<WheelDbContext> options) : DbContext(options)
{
    public DbSet<SavedRuleSet> SavedRuleSets => Set<SavedRuleSet>();

    public DbSet<ScanRun> ScanRuns => Set<ScanRun>();

    public DbSet<ScanCandidate> ScanCandidates => Set<ScanCandidate>();

    /// <summary>The scheduled scan's pause and pinned filter: one row (FR-4, D-29).</summary>
    public DbSet<ScanScheduleState> ScanScheduleStates => Set<ScanScheduleState>();

    public DbSet<WheelCycle> WheelCycles => Set<WheelCycle>();

    public DbSet<Leg> Legs => Set<Leg>();

    /// <summary>Each leg's terms before every change the user made to it (FR-8.4).</summary>
    public DbSet<LegRevision> LegRevisions => Set<LegRevision>();

    public DbSet<CycleRevision> CycleRevisions => Set<CycleRevision>();

    /// <summary>Each scanned put's daily path to expiry, read once it has expired (FR-12).</summary>
    public DbSet<PutPath> PutPaths => Set<PutPath>();

    /// <summary>The backtest's cache of underlying sessions (FR-13.1).</summary>
    public DbSet<BacktestUnderlyingBar> BacktestUnderlyingBars => Set<BacktestUnderlyingBar>();

    /// <summary>The backtest's cache of option sessions with their solved IV and delta (FR-13.1, FR-13.4).</summary>
    public DbSet<BacktestOptionBar> BacktestOptionBars => Set<BacktestOptionBar>();

    /// <summary>The backtest's cache of cash dividends (FR-13.1).</summary>
    public DbSet<BacktestDividend> BacktestDividends => Set<BacktestDividend>();

    /// <summary>What the backtest's cache holds, by ticker and date range (FR-13.1).</summary>
    public DbSet<BacktestDataLoad> BacktestDataLoads => Set<BacktestDataLoad>();

    public DbSet<BacktestRun> BacktestRuns => Set<BacktestRun>();

    public DbSet<BacktestCycle> BacktestCycles => Set<BacktestCycle>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // NFR-4: one exact scale for money, prices and ratios alike; Npgsql already maps DateTimeOffset to
        // timestamptz and refuses a non-UTC offset on write.
        configurationBuilder.Properties<decimal>().HavePrecision(18, 6);

        configurationBuilder.Properties<OptionRight>().HaveConversion<string>().HaveMaxLength(8);
        configurationBuilder.Properties<LegKind>().HaveConversion<string>().HaveMaxLength(32);
        configurationBuilder.Properties<LegChange>().HaveConversion<string>().HaveMaxLength(16);
        configurationBuilder.Properties<CycleChange>().HaveConversion<string>().HaveMaxLength(16);
        configurationBuilder.Properties<DataFreshness>().HaveConversion<string>().HaveMaxLength(16);
        configurationBuilder.Properties<RunStatus>().HaveConversion<string>().HaveMaxLength(16);
        configurationBuilder.Properties<ScanTrigger>().HaveConversion<string>().HaveMaxLength(16);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasSequence<long>(Configurations.SavedRuleSetConfiguration.SetIdSequence);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WheelDbContext).Assembly);
    }
}
