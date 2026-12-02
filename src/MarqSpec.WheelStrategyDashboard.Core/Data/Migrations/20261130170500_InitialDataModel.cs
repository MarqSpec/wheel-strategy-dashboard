using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MarqSpec.WheelStrategyDashboard.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialDataModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SavedRuleSet",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ProfitTakePercent = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    RollAtDaysToExpiry = table.Column<int>(type: "integer", nullable: false),
                    RollWhenStrikeTested = table.Column<bool>(type: "boolean", nullable: false),
                    StopLossMultiple = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    MaxDaysToExpiry = table.Column<int>(type: "integer", nullable: false),
                    MaxDelta = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    MaxSpreadPercent = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    MinDaysToExpiry = table.Column<int>(type: "integer", nullable: false),
                    MinDelta = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    MinOpenInterest = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedRuleSet", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BacktestRun",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    SavedRuleSetId = table.Column<long>(type: "bigint", nullable: false),
                    Tickers = table.Column<List<string>>(type: "text[]", nullable: false),
                    FromDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ToDate = table.Column<DateOnly>(type: "date", nullable: false),
                    StartingCash = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    FillModelJson = table.Column<string>(type: "jsonb", nullable: false),
                    DataFromDate = table.Column<DateOnly>(type: "date", nullable: true),
                    DataToDate = table.Column<DateOnly>(type: "date", nullable: true),
                    AssumptionsJson = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BacktestRun", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BacktestRun_SavedRuleSet_SavedRuleSetId",
                        column: x => x.SavedRuleSetId,
                        principalTable: "SavedRuleSet",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScanRun",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CashBudget = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    FilterJson = table.Column<string>(type: "jsonb", nullable: false),
                    SavedRuleSetId = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScanRun", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScanRun_SavedRuleSet_SavedRuleSetId",
                        column: x => x.SavedRuleSetId,
                        principalTable: "SavedRuleSet",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BacktestCycle",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    BacktestRunId = table.Column<long>(type: "bigint", nullable: false),
                    Underlying = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OpenedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ClosedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    Collateral = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    PremiumCollected = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    RealizedReturn = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    LegsJson = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BacktestCycle", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BacktestCycle_BacktestRun_BacktestRunId",
                        column: x => x.BacktestRunId,
                        principalTable: "BacktestRun",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ScanCandidate",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ScanRunId = table.Column<long>(type: "bigint", nullable: false),
                    Underlying = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    UnderlyingPrice = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    Strike = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    Expiry = table.Column<DateOnly>(type: "date", nullable: false),
                    Dte = table.Column<int>(type: "integer", nullable: false),
                    Delta = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    PremiumPerShare = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    SpreadPercent = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    OpenInterest = table.Column<int>(type: "integer", nullable: true),
                    Collateral = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    ProjectedAnnualizedReturn = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    Freshness = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    QuotedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScanCandidate", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScanCandidate_ScanRun_ScanRunId",
                        column: x => x.ScanRunId,
                        principalTable: "ScanRun",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WheelCycle",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Underlying = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OpenedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SavedRuleSetId = table.Column<long>(type: "bigint", nullable: false),
                    ScanCandidateId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WheelCycle", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WheelCycle_SavedRuleSet_SavedRuleSetId",
                        column: x => x.SavedRuleSetId,
                        principalTable: "SavedRuleSet",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WheelCycle_ScanCandidate_ScanCandidateId",
                        column: x => x.ScanCandidateId,
                        principalTable: "ScanCandidate",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Leg",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WheelCycleId = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Underlying = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Strike = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    Expiry = table.Column<DateOnly>(type: "date", nullable: false),
                    Right = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Contracts = table.Column<int>(type: "integer", nullable: false),
                    PremiumPerShare = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    BuyBackPerShare = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    Fees = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    FilledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReplacesLegId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Leg", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Leg_Leg_ReplacesLegId",
                        column: x => x.ReplacesLegId,
                        principalTable: "Leg",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Leg_WheelCycle_WheelCycleId",
                        column: x => x.WheelCycleId,
                        principalTable: "WheelCycle",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BacktestCycle_BacktestRunId",
                table: "BacktestCycle",
                column: "BacktestRunId");

            migrationBuilder.CreateIndex(
                name: "IX_BacktestRun_SavedRuleSetId",
                table: "BacktestRun",
                column: "SavedRuleSetId");

            migrationBuilder.CreateIndex(
                name: "IX_BacktestRun_StartedAt",
                table: "BacktestRun",
                column: "StartedAt");

            migrationBuilder.CreateIndex(
                name: "IX_Leg_ReplacesLegId",
                table: "Leg",
                column: "ReplacesLegId");

            migrationBuilder.CreateIndex(
                name: "IX_Leg_WheelCycleId_FilledAt",
                table: "Leg",
                columns: new[] { "WheelCycleId", "FilledAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SavedRuleSet_Name",
                table: "SavedRuleSet",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScanCandidate_ScanRunId",
                table: "ScanCandidate",
                column: "ScanRunId");

            migrationBuilder.CreateIndex(
                name: "IX_ScanCandidate_Underlying_ScanRunId",
                table: "ScanCandidate",
                columns: new[] { "Underlying", "ScanRunId" });

            migrationBuilder.CreateIndex(
                name: "IX_ScanRun_SavedRuleSetId",
                table: "ScanRun",
                column: "SavedRuleSetId");

            migrationBuilder.CreateIndex(
                name: "IX_ScanRun_StartedAt",
                table: "ScanRun",
                column: "StartedAt");

            migrationBuilder.CreateIndex(
                name: "IX_WheelCycle_SavedRuleSetId",
                table: "WheelCycle",
                column: "SavedRuleSetId");

            migrationBuilder.CreateIndex(
                name: "IX_WheelCycle_ScanCandidateId",
                table: "WheelCycle",
                column: "ScanCandidateId");

            migrationBuilder.CreateIndex(
                name: "IX_WheelCycle_Underlying",
                table: "WheelCycle",
                column: "Underlying");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BacktestCycle");

            migrationBuilder.DropTable(
                name: "Leg");

            migrationBuilder.DropTable(
                name: "BacktestRun");

            migrationBuilder.DropTable(
                name: "WheelCycle");

            migrationBuilder.DropTable(
                name: "ScanCandidate");

            migrationBuilder.DropTable(
                name: "ScanRun");

            migrationBuilder.DropTable(
                name: "SavedRuleSet");
        }
    }
}
