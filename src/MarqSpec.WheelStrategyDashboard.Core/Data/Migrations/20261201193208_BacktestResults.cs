using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MarqSpec.WheelStrategyDashboard.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class BacktestResults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "AnnualizedReturn",
                table: "BacktestRun",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AssignmentCount",
                table: "BacktestRun",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CalledAwayCount",
                table: "BacktestRun",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ClosedCycleCount",
                table: "BacktestRun",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DataSettingsJson",
                table: "BacktestRun",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<decimal>(
                name: "EndingEquity",
                table: "BacktestRun",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EquityJson",
                table: "BacktestRun",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Freshness",
                table: "BacktestRun",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "MaxDrawdown",
                table: "BacktestRun",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RulesJson",
                table: "BacktestRun",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<string>(
                name: "StopReason",
                table: "BacktestRun",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TotalReturn",
                table: "BacktestRun",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TradingDays",
                table: "BacktestRun",
                type: "integer",
                nullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "RealizedReturn",
                table: "BacktestCycle",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6);

            migrationBuilder.AddColumn<decimal>(
                name: "Dividends",
                table: "BacktestCycle",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "RealizedPnl",
                table: "BacktestCycle",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AnnualizedReturn",
                table: "BacktestRun");

            migrationBuilder.DropColumn(
                name: "AssignmentCount",
                table: "BacktestRun");

            migrationBuilder.DropColumn(
                name: "CalledAwayCount",
                table: "BacktestRun");

            migrationBuilder.DropColumn(
                name: "ClosedCycleCount",
                table: "BacktestRun");

            migrationBuilder.DropColumn(
                name: "DataSettingsJson",
                table: "BacktestRun");

            migrationBuilder.DropColumn(
                name: "EndingEquity",
                table: "BacktestRun");

            migrationBuilder.DropColumn(
                name: "EquityJson",
                table: "BacktestRun");

            migrationBuilder.DropColumn(
                name: "Freshness",
                table: "BacktestRun");

            migrationBuilder.DropColumn(
                name: "MaxDrawdown",
                table: "BacktestRun");

            migrationBuilder.DropColumn(
                name: "RulesJson",
                table: "BacktestRun");

            migrationBuilder.DropColumn(
                name: "StopReason",
                table: "BacktestRun");

            migrationBuilder.DropColumn(
                name: "TotalReturn",
                table: "BacktestRun");

            migrationBuilder.DropColumn(
                name: "TradingDays",
                table: "BacktestRun");

            migrationBuilder.DropColumn(
                name: "Dividends",
                table: "BacktestCycle");

            migrationBuilder.DropColumn(
                name: "RealizedPnl",
                table: "BacktestCycle");

            migrationBuilder.AlterColumn<decimal>(
                name: "RealizedReturn",
                table: "BacktestCycle",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);
        }
    }
}
