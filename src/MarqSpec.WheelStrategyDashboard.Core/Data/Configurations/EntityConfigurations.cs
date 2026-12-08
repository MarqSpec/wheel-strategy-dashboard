using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MarqSpec.WheelStrategyDashboard.Core.Data.Configurations;


/// <summary>Ticker and JSON column settings every entity shares.</summary>
internal static class ColumnExtensions
{
    public const int TickerLength = 16;

    public static PropertyBuilder<string> IsTicker(this PropertyBuilder<string> property) =>
        property.HasMaxLength(TickerLength).IsRequired();

    public const int VoidReasonLength = 200;

    public static PropertyBuilder<string?> IsVoidReason(this PropertyBuilder<string?> property) =>
        property.HasMaxLength(VoidReasonLength);

    public static PropertyBuilder<string> IsJsonDocument(this PropertyBuilder<string> property) =>
        property.HasColumnType("jsonb").IsRequired();
}

internal sealed class SavedRuleSetConfiguration : IEntityTypeConfiguration<SavedRuleSet>
{
    /// <summary>The sequence a new rule set's <see cref="SavedRuleSet.SetId"/> is drawn from.</summary>
    public const string SetIdSequence = "SavedRuleSetSetId";

    public const int NameLength = 100;

    public void Configure(EntityTypeBuilder<SavedRuleSet> builder)
    {
        builder.ToTable("SavedRuleSet", t => t.HasCheckConstraint("CK_SavedRuleSet_Version", "\"Version\" >= 1"));
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Name).HasMaxLength(NameLength).IsRequired();
        builder.HasIndex(r => r.Name);

        // D-30: each edit saves the next version of a set; the unique pair refuses two edits of one version.
        builder.Property(r => r.SetId).HasDefaultValueSql($"nextval('\"{SetIdSequence}\"')");
        builder.HasIndex(r => new { r.SetId, r.Version }).IsUnique();

        // D-11: the domain RuleSet is stored as it is, one column per rule, in this row.
        builder.ComplexProperty(r => r.Rules, rules =>
        {
            rules.IsRequired();
            rules.ComplexProperty(x => x.Entry, entry =>
            {
                entry.IsRequired();
                entry.Property(e => e.MinDaysToExpiry).HasColumnName("MinDaysToExpiry");
                entry.Property(e => e.MaxDaysToExpiry).HasColumnName("MaxDaysToExpiry");
                entry.Property(e => e.MinDelta).HasColumnName("MinDelta");
                entry.Property(e => e.MaxDelta).HasColumnName("MaxDelta");
                entry.Property(e => e.MinOpenInterest).HasColumnName("MinOpenInterest");
                entry.Property(e => e.MaxSpreadPercent).HasColumnName("MaxSpreadPercent");
            });
            rules.ComplexProperty(x => x.Cutoffs, cutoffs =>
            {
                cutoffs.IsRequired();
                cutoffs.Property(c => c.ProfitTakePercent).HasColumnName("ProfitTakePercent");
                cutoffs.Property(c => c.RollAtDaysToExpiry).HasColumnName("RollAtDaysToExpiry");
                cutoffs.Property(c => c.RollWhenStrikeTested).HasColumnName("RollWhenStrikeTested");
                cutoffs.Property(c => c.StopLossMultiple).HasColumnName("StopLossMultiple");
            });
        });
    }
}

internal sealed class ScanRunConfiguration : IEntityTypeConfiguration<ScanRun>
{
    public const int StopReasonLength = 300;

    public void Configure(EntityTypeBuilder<ScanRun> builder)
    {
        builder.ToTable("ScanRun");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.FilterJson).IsJsonDocument();
        builder.Property(r => r.StopReason).HasMaxLength(StopReasonLength);
        builder.Property(r => r.StartTicker).HasMaxLength(ColumnExtensions.TickerLength);
        builder.Property(r => r.NextTicker).HasMaxLength(ColumnExtensions.TickerLength);
        builder.HasIndex(r => r.StartedAt);
        builder.HasOne(r => r.SavedRuleSet).WithMany().HasForeignKey(r => r.SavedRuleSetId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(r => r.Candidates).WithOne(c => c.ScanRun).HasForeignKey(c => c.ScanRunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ScanScheduleStateConfiguration : IEntityTypeConfiguration<ScanScheduleState>
{
    public void Configure(EntityTypeBuilder<ScanScheduleState> builder)
    {
        builder.ToTable("ScanScheduleState", t => t.HasCheckConstraint("CK_ScanScheduleState_OneRow", "\"Id\" = 1"));
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.FilterJson).HasColumnType("jsonb");
    }
}

internal sealed class ScanCandidateConfiguration : IEntityTypeConfiguration<ScanCandidate>
{
    public void Configure(EntityTypeBuilder<ScanCandidate> builder)
    {
        builder.ToTable("ScanCandidate");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Underlying).IsTicker();
        builder.Property(c => c.ClosesJson).IsJsonDocument().HasDefaultValueSql("'[]'::jsonb");
        builder.Property(c => c.LiquidityJson).IsJsonDocument().HasDefaultValueSql("'[]'::jsonb");
        builder.HasIndex(c => new { c.Underlying, c.ScanRunId });
    }
}

internal sealed class WheelCycleConfiguration : IEntityTypeConfiguration<WheelCycle>
{
    public void Configure(EntityTypeBuilder<WheelCycle> builder)
    {
        builder.ToTable("WheelCycle");
        builder.HasKey(w => w.Id);
        builder.Property(w => w.Underlying).IsTicker();
        builder.HasIndex(w => w.Underlying);
        builder.HasOne(w => w.SavedRuleSet).WithMany().HasForeignKey(w => w.SavedRuleSetId).OnDelete(DeleteBehavior.Restrict);
        // FR-10: a linked candidate outlives scan retention; deleting it from under the link is refused.
        builder.HasOne(w => w.ScanCandidate).WithMany().HasForeignKey(w => w.ScanCandidateId)
            .IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(w => w.Legs).WithOne(l => l.WheelCycle).HasForeignKey(l => l.WheelCycleId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Property(w => w.VoidReason).IsVoidReason();
    }
}

internal sealed class LegConfiguration : IEntityTypeConfiguration<Leg>
{
    public void Configure(EntityTypeBuilder<Leg> builder)
    {
        builder.ToTable("Leg");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Underlying).IsTicker();
        builder.HasIndex(l => new { l.WheelCycleId, l.FilledAt });
        builder.HasOne(l => l.ReplacesLeg).WithMany().HasForeignKey(l => l.ReplacesLegId)
            .IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.Property(l => l.VoidReason).IsVoidReason();
        builder.HasMany(l => l.Revisions).WithOne(r => r.Leg).HasForeignKey(r => r.LegId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class LegRevisionConfiguration : IEntityTypeConfiguration<LegRevision>
{
    public void Configure(EntityTypeBuilder<LegRevision> builder)
    {
        builder.ToTable("LegRevision");
        builder.HasKey(r => r.Id);
        builder.HasIndex(r => new { r.LegId, r.ChangedAt });
        builder.Property(r => r.Reason).IsVoidReason();
    }
}

internal sealed class CycleRevisionConfiguration : IEntityTypeConfiguration<CycleRevision>
{
    public void Configure(EntityTypeBuilder<CycleRevision> builder)
    {
        builder.ToTable("CycleRevision");
        builder.HasKey(r => r.Id);
        builder.HasIndex(r => new { r.WheelCycleId, r.ChangedAt });
        builder.Property(r => r.Reason).IsVoidReason();
        builder.HasOne(r => r.WheelCycle).WithMany(c => c.Revisions).HasForeignKey(r => r.WheelCycleId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class BacktestRunConfiguration : IEntityTypeConfiguration<BacktestRun>
{
    public void Configure(EntityTypeBuilder<BacktestRun> builder)
    {
        builder.ToTable("BacktestRun");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Tickers).IsRequired();
        builder.Property(r => r.FillModelJson).IsJsonDocument();
        builder.Property(r => r.AssumptionsJson).IsJsonDocument();
        builder.Property(r => r.RulesJson).IsJsonDocument();
        builder.Property(r => r.DataSettingsJson).IsJsonDocument();
        builder.Property(r => r.EquityJson).HasColumnType("jsonb");
        builder.Property(r => r.StopReason).HasMaxLength(500);
        builder.HasIndex(r => r.StartedAt);
        builder.HasOne(r => r.SavedRuleSet).WithMany().HasForeignKey(r => r.SavedRuleSetId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(r => r.Cycles).WithOne(c => c.BacktestRun).HasForeignKey(c => c.BacktestRunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class BacktestCycleConfiguration : IEntityTypeConfiguration<BacktestCycle>
{
    public void Configure(EntityTypeBuilder<BacktestCycle> builder)
    {
        builder.ToTable("BacktestCycle");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Underlying).IsTicker();
        builder.Property(c => c.LegsJson).IsJsonDocument();
    }
}

internal sealed class PutPathConfiguration : IEntityTypeConfiguration<PutPath>
{
    public void Configure(EntityTypeBuilder<PutPath> builder)
    {
        builder.ToTable("PutPath");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Underlying).IsTicker();
        builder.Property(p => p.DaysJson).IsJsonDocument();
        builder.HasIndex(p => new { p.Underlying, p.Expiry, p.Strike }).IsUnique();
    }
}

internal sealed class BacktestUnderlyingBarConfiguration : IEntityTypeConfiguration<BacktestUnderlyingBar>
{
    public void Configure(EntityTypeBuilder<BacktestUnderlyingBar> builder)
    {
        builder.ToTable("BacktestUnderlyingBar");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Underlying).IsTicker();
        builder.Property(b => b.Feed).HasMaxLength(32);
        builder.HasIndex(b => new { b.Underlying, b.Date, b.Feed }).IsUnique();
    }
}

internal sealed class BacktestOptionBarConfiguration : IEntityTypeConfiguration<BacktestOptionBar>
{
    public void Configure(EntityTypeBuilder<BacktestOptionBar> builder)
    {
        builder.ToTable("BacktestOptionBar");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Underlying).IsTicker();
        builder.Property(b => b.Feed).HasMaxLength(32);
        builder.HasIndex(b => new { b.Underlying, b.Expiry, b.Right, b.Strike, b.Date, b.Feed }).IsUnique();
        builder.HasIndex(b => new { b.Underlying, b.Date });
    }
}

internal sealed class BacktestDividendConfiguration : IEntityTypeConfiguration<BacktestDividend>
{
    public void Configure(EntityTypeBuilder<BacktestDividend> builder)
    {
        builder.ToTable("BacktestDividend");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Underlying).IsTicker();
        builder.Property(d => d.Feed).HasMaxLength(32);
        builder.HasIndex(d => new { d.Underlying, d.ExDate, d.Feed }).IsUnique();
    }
}

internal sealed class BacktestDataLoadConfiguration : IEntityTypeConfiguration<BacktestDataLoad>
{
    public void Configure(EntityTypeBuilder<BacktestDataLoad> builder)
    {
        builder.ToTable("BacktestDataLoad");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Underlying).IsTicker();
        builder.Property(l => l.Feed).HasMaxLength(32);
        // A sessions-only load has no rate; NULLS NOT DISTINCT keeps it unique too.
        builder.HasIndex(l => new { l.Underlying, l.Feed, l.FirstDate, l.LastDate, l.MaxDaysToExpiry, l.StrikeBandPercent, l.RiskFreeRate })
            .IsUnique()
            .AreNullsDistinct(false);
    }
}
