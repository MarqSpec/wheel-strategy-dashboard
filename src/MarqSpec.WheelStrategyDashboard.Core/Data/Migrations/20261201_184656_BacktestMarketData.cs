using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MarqSpec.WheelStrategyDashboard.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class BacktestMarketData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BacktestDataLoad",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Underlying = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    FirstDate = table.Column<DateOnly>(type: "date", nullable: false),
                    LastDate = table.Column<DateOnly>(type: "date", nullable: false),
                    MaxDaysToExpiry = table.Column<int>(type: "integer", nullable: false),
                    StrikeBandPercent = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    RiskFreeRate = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    LoadedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Freshness = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ContractCount = table.Column<int>(type: "integer", nullable: false),
                    OptionBarCount = table.Column<int>(type: "integer", nullable: false),
                    UnknownCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BacktestDataLoad", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BacktestDividend",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Underlying = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ExDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Cash = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BacktestDividend", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BacktestOptionBar",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Underlying = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Expiry = table.Column<DateOnly>(type: "date", nullable: false),
                    Right = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Strike = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Close = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    Volume = table.Column<long>(type: "bigint", nullable: false),
                    TradeCount = table.Column<long>(type: "bigint", nullable: false),
                    UnderlyingClose = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    RiskFreeRate = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    ImpliedVolatility = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    Delta = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    Freshness = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BacktestOptionBar", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BacktestUnderlyingBar",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Underlying = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Open = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    High = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    Low = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    Close = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    Freshness = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BacktestUnderlyingBar", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BacktestDataLoad_Underlying_FirstDate",
                table: "BacktestDataLoad",
                columns: new[] { "Underlying", "FirstDate" });

            migrationBuilder.CreateIndex(
                name: "IX_BacktestDividend_Underlying_ExDate",
                table: "BacktestDividend",
                columns: new[] { "Underlying", "ExDate" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BacktestOptionBar_Underlying_Date",
                table: "BacktestOptionBar",
                columns: new[] { "Underlying", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_BacktestOptionBar_Underlying_Expiry_Right_Strike_Date",
                table: "BacktestOptionBar",
                columns: new[] { "Underlying", "Expiry", "Right", "Strike", "Date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BacktestUnderlyingBar_Underlying_Date",
                table: "BacktestUnderlyingBar",
                columns: new[] { "Underlying", "Date" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BacktestDataLoad");

            migrationBuilder.DropTable(
                name: "BacktestDividend");

            migrationBuilder.DropTable(
                name: "BacktestOptionBar");

            migrationBuilder.DropTable(
                name: "BacktestUnderlyingBar");
        }
    }
}
