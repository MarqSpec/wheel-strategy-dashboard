using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MarqSpec.WheelStrategyDashboard.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class BacktestRateNullable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BacktestDataLoad_Underlying_Feed_FirstDate_LastDate_MaxDays~",
                table: "BacktestDataLoad");

            migrationBuilder.AlterColumn<decimal>(
                name: "RiskFreeRate",
                table: "BacktestOptionBar",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6);

            migrationBuilder.AlterColumn<decimal>(
                name: "RiskFreeRate",
                table: "BacktestDataLoad",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6);

            // A History or scanner bar was stored at rate 0 with no IV, and a stored row cannot say which wrote it.
            // The tables are a cache, so every rate-0 option bar and every rate-0 backtest load is cleared, and a
            // backtest at 0 solves them again. A sessions-only load (0 days to expiry) keeps its dates with no rate.
            migrationBuilder.Sql("""
                DELETE FROM "BacktestOptionBar" WHERE "RiskFreeRate" = 0;
                DELETE FROM "BacktestDataLoad" WHERE "RiskFreeRate" = 0 AND "MaxDaysToExpiry" > 0;
                UPDATE "BacktestDataLoad" SET "RiskFreeRate" = NULL WHERE "MaxDaysToExpiry" = 0;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_BacktestDataLoad_Underlying_Feed_FirstDate_LastDate_MaxDays~",
                table: "BacktestDataLoad",
                columns: new[] { "Underlying", "Feed", "FirstDate", "LastDate", "MaxDaysToExpiry", "StrikeBandPercent", "RiskFreeRate" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BacktestDataLoad_Underlying_Feed_FirstDate_LastDate_MaxDays~",
                table: "BacktestDataLoad");

            // Back to the old sentinel: a row with no rate is stored at 0 again.
            migrationBuilder.Sql("""
                UPDATE "BacktestOptionBar" SET "RiskFreeRate" = 0 WHERE "RiskFreeRate" IS NULL;
                UPDATE "BacktestDataLoad" SET "RiskFreeRate" = 0 WHERE "RiskFreeRate" IS NULL;
                """);

            migrationBuilder.AlterColumn<decimal>(
                name: "RiskFreeRate",
                table: "BacktestOptionBar",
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

            migrationBuilder.AlterColumn<decimal>(
                name: "RiskFreeRate",
                table: "BacktestDataLoad",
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

            migrationBuilder.CreateIndex(
                name: "IX_BacktestDataLoad_Underlying_Feed_FirstDate_LastDate_MaxDays~",
                table: "BacktestDataLoad",
                columns: new[] { "Underlying", "Feed", "FirstDate", "LastDate", "MaxDaysToExpiry", "StrikeBandPercent", "RiskFreeRate" },
                unique: true);
        }
    }
}
