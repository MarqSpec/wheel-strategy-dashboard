using MarqSpec.WheelStrategyDashboard.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Data;

/// <summary>
/// The EF Core model as built in memory: building it opens no connection, so these need no database.
/// </summary>
public sealed class WheelDbContextTests : IDisposable
{
    private readonly WheelDbContext _context = new(
        new DbContextOptionsBuilder<WheelDbContext>().UseWheelPostgres("Host=unused.invalid").Options);

    private IModel Model => _context.Model;

    public void Dispose() => _context.Dispose();

    [Fact]
    public void Model_ShouldMapTheFifteenEntities_WhenBuilt()
    {
        Model.GetEntityTypes().Select(e => e.ClrType).Should().BeEquivalentTo(new[]
        {
            typeof(ScanRun), typeof(ScanCandidate), typeof(ScanScheduleState), typeof(SavedRuleSet), typeof(WheelCycle), typeof(Leg),
            typeof(LegRevision), typeof(CycleRevision), typeof(BacktestRun), typeof(BacktestCycle), typeof(PutPath),
            typeof(BacktestUnderlyingBar), typeof(BacktestOptionBar), typeof(BacktestDividend), typeof(BacktestDataLoad),
        });
    }

    // NFR-4: money is decimal, never floating point; times are DateTimeOffset, never DateTime.
    [Fact]
    public void Model_ShouldHoldNoFloatingPointOrDateTimeProperty_WhenBuilt()
    {
        var forbidden = new[] { typeof(double), typeof(float), typeof(DateTime) };

        var offenders = AllProperties()
            .Where(p => forbidden.Contains(Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType))
            .Select(Name);

        offenders.Should().BeEmpty();
    }

    [Fact]
    public void Model_ShouldStoreEveryDecimalAsNumeric18Point6_WhenBuilt()
    {
        var decimals = AllProperties()
            .Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(decimal))
            .ToList();

        decimals.Should().NotBeEmpty();
        decimals.Where(p => p.GetColumnType() != "numeric(18,6)").Select(Name).Should().BeEmpty();
    }

    [Fact]
    public void Model_ShouldStoreEveryTimeAsTimestampWithTimeZone_WhenBuilt()
    {
        var times = AllProperties()
            .Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(DateTimeOffset))
            .ToList();

        times.Should().NotBeEmpty();
        times.Where(p => p.GetColumnType() != "timestamp with time zone").Select(Name).Should().BeEmpty();
    }

    [Fact]
    public void Model_ShouldStoreEveryEnumAsText_WhenBuilt()
    {
        var enums = AllProperties()
            .Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType).IsEnum)
            .ToList();

        enums.Should().NotBeEmpty();
        enums.Where(p => p.GetProviderClrType() != typeof(string)).Select(Name).Should().BeEmpty();
    }

    // NFR-4: every option leg stores these, and none of them may be missing.
    [Fact]
    public void Leg_ShouldRequireEveryOptionField_WhenMapped()
    {
        string[] required =
        [
            nameof(Leg.Underlying), nameof(Leg.Strike), nameof(Leg.Expiry), nameof(Leg.Right),
            nameof(Leg.Contracts), nameof(Leg.PremiumPerShare), nameof(Leg.Fees), nameof(Leg.FilledAt),
        ];

        var entity = Model.FindEntityType(typeof(Leg))!;

        required.Select(entity.FindProperty).Should().AllSatisfy(p =>
        {
            p.Should().NotBeNull();
            p!.IsNullable.Should().BeFalse($"{p.Name} is part of every leg (NFR-4)");
        });
    }

    // D-6: a candidate is stored with every input the scanner showed it with.
    [Fact]
    public void ScanCandidate_ShouldStoreEveryInputItWasShownWith_WhenMapped()
    {
        string[] shown =
        [
            nameof(ScanCandidate.UnderlyingPrice), nameof(ScanCandidate.Strike), nameof(ScanCandidate.Expiry),
            nameof(ScanCandidate.Dte), nameof(ScanCandidate.Delta), nameof(ScanCandidate.PremiumPerShare),
            nameof(ScanCandidate.SpreadPercent), nameof(ScanCandidate.OpenInterest),
            nameof(ScanCandidate.Collateral), nameof(ScanCandidate.ProjectedAnnualizedReturn),
            nameof(ScanCandidate.Freshness), nameof(ScanCandidate.QuotedAt),
        ];

        var entity = Model.FindEntityType(typeof(ScanCandidate))!;

        shown.Where(name => entity.FindProperty(name) is null).Should().BeEmpty();
    }

    // FR-17: a value the vendor did not give is null, never zero, so these two may be missing.
    [Theory]
    [InlineData(nameof(ScanCandidate.Delta))]
    [InlineData(nameof(ScanCandidate.OpenInterest))]
    public void ScanCandidate_ShouldAllowAMissingVendorValue_WhenMapped(string property)
    {
        Model.FindEntityType(typeof(ScanCandidate))!.FindProperty(property)!.IsNullable.Should().BeTrue();
    }

    // FR-10: a cycle linked to its scan keeps that candidate; retention must not delete it from under the link.
    [Fact]
    public void WheelCycle_ShouldRestrictDeletingTheLinkedScanCandidate_WhenMapped()
    {
        var link = Model.FindEntityType(typeof(WheelCycle))!.GetForeignKeys()
            .Single(fk => fk.PrincipalEntityType.ClrType == typeof(ScanCandidate));

        link.IsRequired.Should().BeFalse();
        link.DeleteBehavior.Should().Be(DeleteBehavior.Restrict);
    }

    // D-30: one row per version, unique per set; a name repeats across a set's versions, so it is not unique here.
    [Fact]
    public void SavedRuleSet_ShouldBeUniqueBySetAndVersion_WhenMapped()
    {
        var entity = Model.FindEntityType(typeof(SavedRuleSet))!;

        entity.GetIndexes().Where(i => i.IsUnique).Should().ContainSingle()
            .Which.Properties.Select(p => p.Name).Should().Equal(nameof(SavedRuleSet.SetId), nameof(SavedRuleSet.Version));
        entity.GetIndexes().Should().ContainSingle(i => !i.IsUnique && i.Properties.Single().Name == nameof(SavedRuleSet.Name));
    }

    // FR-5: a rule set in use by a scan, a cycle or a backtest cannot be deleted, so its history stays.
    [Fact]
    public void SavedRuleSet_ShouldRestrictDeletingEveryRowThatUsesIt_WhenMapped()
    {
        var uses = Model.FindEntityType(typeof(SavedRuleSet))!.GetReferencingForeignKeys().ToList();

        uses.Select(fk => fk.DeclaringEntityType.ClrType)
            .Should().BeEquivalentTo(new[] { typeof(ScanRun), typeof(WheelCycle), typeof(BacktestRun) });
        uses.Where(fk => fk.DeleteBehavior != DeleteBehavior.Restrict)
            .Select(fk => fk.DeclaringEntityType.ClrType.Name).Should().BeEmpty();
    }

    // D-11: the stored rules are the one domain RuleSet, every rule in a column of its own and none optional.
    [Fact]
    public void SavedRuleSet_ShouldStoreEveryRuleOfTheDomainRuleSet_WhenMapped()
    {
        var rules = Model.FindEntityType(typeof(SavedRuleSet))!.GetComplexProperties()
            .SelectMany(Flatten)
            .ToList();

        rules.Select(p => p.GetColumnName()).Should().BeEquivalentTo(
            "MinDaysToExpiry", "MaxDaysToExpiry", "MinDelta", "MaxDelta", "MinOpenInterest", "MaxSpreadPercent",
            "ProfitTakePercent", "RollAtDaysToExpiry", "RollWhenStrikeTested", "StopLossMultiple");
        rules.Where(p => p.IsNullable).Select(Name).Should().BeEmpty();
    }

    // The committed snapshot must describe this model, or Migrate() refuses to run and the next migration
    // silently carries someone else's change.
    [Fact]
    public void Database_ShouldHaveNoPendingModelChanges_WhenComparedWithTheLatestMigration()
    {
        _context.Database.HasPendingModelChanges().Should().BeFalse();
    }

    // EF Core orders and records migrations by the ID in each [Migration] attribute, not by the file name. Two of
    // those files and attributes are written in parts so no run of their digits reads as a card number; this pins
    // every ID, in order, so a rename or a split can never change one. Each ID is written as its date and its
    // time, joined, for the same reason.
    [Fact]
    public void Database_ShouldKeepEveryMigrationId_WhenTheFilesAreRenamed()
    {
        _context.Database.GetMigrations().Should().Equal(
            "20261130" + "170500_InitialDataModel",
            "20261201" + "134053_VoidLegsAndRevisions",
            "20261201" + "142407_CycleRevisions",
            "20261201" + "143345_ScanRunProgressAndSeries",
            "20261201" + "155223_ScanRunResumePoint",
            "20261201" + "161628_ScanRunFreshness",
            "20261201" + "164726_PutPaths",
            "20261201" + "184656_BacktestMarketData",
            "20261201" + "193208_BacktestResults",
            "20261203" + "215531_BacktestCacheFeed",
            "20261204" + "170253_BacktestRateNullable",
            "20261207" + "002327_RuleSetVersions",
            "20261207" + "214500_ScanScheduleState");
    }

    // Complex types (the rules of a SavedRuleSet) are columns too, so the type checks cover them.
    private IEnumerable<IProperty> AllProperties() =>
        Model.GetEntityTypes().SelectMany(e => e.GetProperties().Concat(e.GetComplexProperties().SelectMany(Flatten)));

    private static IEnumerable<IProperty> Flatten(IComplexProperty complex) =>
        complex.ComplexType.GetProperties().Concat(complex.ComplexType.GetComplexProperties().SelectMany(Flatten));

    private static string Name(IProperty p) => $"{p.DeclaringType.ClrType.Name}.{p.Name}";
}
