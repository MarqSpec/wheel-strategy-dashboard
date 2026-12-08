using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MarqSpec.WheelStrategyDashboard.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class BacktestCacheFeed : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BacktestUnderlyingBar_Underlying_Date",
                table: "BacktestUnderlyingBar");

            migrationBuilder.DropIndex(
                name: "IX_BacktestOptionBar_Underlying_Expiry_Right_Strike_Date",
                table: "BacktestOptionBar");

            migrationBuilder.DropIndex(
                name: "IX_BacktestDataLoad_Underlying_FirstDate",
                table: "BacktestDataLoad");

            migrationBuilder.DropIndex(
                name: "IX_BacktestDividend_Underlying_ExDate",
                table: "BacktestDividend");

            // A migration cannot know which feed wrote a row. The tables are a cache, so they are cleared
            // rather than labelled. 
            migrationBuilder.Sql("""
                DELETE FROM "BacktestOptionBar";
                DELETE FROM "BacktestUnderlyingBar";
                DELETE FROM "BacktestDividend";
                DELETE FROM "BacktestDataLoad";
                """);

            migrationBuilder.AddColumn<string>(
                name: "Feed",
                table: "BacktestUnderlyingBar",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false);

            migrationBuilder.AddColumn<string>(
                name: "Feed",
                table: "BacktestOptionBar",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false);

            migrationBuilder.AddColumn<bool>(
                name: "NoTrade",
                table: "BacktestOptionBar",
                type: "boolean",
                nullable: false);

            migrationBuilder.AddColumn<string>(
                name: "Feed",
                table: "BacktestDataLoad",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false);

            migrationBuilder.AddColumn<string>(
                name: "Feed",
                table: "BacktestDividend",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false);

            migrationBuilder.CreateIndex(
                name: "IX_BacktestUnderlyingBar_Underlying_Date_Feed",
                table: "BacktestUnderlyingBar",
                columns: new[] { "Underlying", "Date", "Feed" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BacktestOptionBar_Underlying_Expiry_Right_Strike_Date_Feed",
                table: "BacktestOptionBar",
                columns: new[] { "Underlying", "Expiry", "Right", "Strike", "Date", "Feed" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BacktestDataLoad_Underlying_Feed_FirstDate_LastDate_MaxDays~",
                table: "BacktestDataLoad",
                columns: new[] { "Underlying", "Feed", "FirstDate", "LastDate", "MaxDaysToExpiry", "StrikeBandPercent", "RiskFreeRate" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BacktestDividend_Underlying_ExDate_Feed",
                table: "BacktestDividend",
                columns: new[] { "Underlying", "ExDate", "Feed" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Lossy. The old key cannot tell two feeds apart, and Up already cleared the cache, so Down clears it
            // again: every bar, dividend and coverage row.
            migrationBuilder.Sql("""
                DELETE FROM "BacktestOptionBar";
                DELETE FROM "BacktestUnderlyingBar";
                DELETE FROM "BacktestDividend";
                DELETE FROM "BacktestDataLoad";
                """);

            migrationBuilder.DropIndex(
                name: "IX_BacktestUnderlyingBar_Underlying_Date_Feed",
                table: "BacktestUnderlyingBar");

            migrationBuilder.DropIndex(
                name: "IX_BacktestOptionBar_Underlying_Expiry_Right_Strike_Date_Feed",
                table: "BacktestOptionBar");

            migrationBuilder.DropIndex(
                name: "IX_BacktestDataLoad_Underlying_Feed_FirstDate_LastDate_MaxDays~",
                table: "BacktestDataLoad");

            migrationBuilder.DropIndex(
                name: "IX_BacktestDividend_Underlying_ExDate_Feed",
                table: "BacktestDividend");

            migrationBuilder.DropColumn(
                name: "Feed",
                table: "BacktestUnderlyingBar");

            migrationBuilder.DropColumn(
                name: "Feed",
                table: "BacktestOptionBar");

            migrationBuilder.DropColumn(
                name: "NoTrade",
                table: "BacktestOptionBar");

            migrationBuilder.DropColumn(
                name: "Feed",
                table: "BacktestDataLoad");

            migrationBuilder.DropColumn(
                name: "Feed",
                table: "BacktestDividend");

            migrationBuilder.CreateIndex(
                name: "IX_BacktestUnderlyingBar_Underlying_Date",
                table: "BacktestUnderlyingBar",
                columns: new[] { "Underlying", "Date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BacktestOptionBar_Underlying_Expiry_Right_Strike_Date",
                table: "BacktestOptionBar",
                columns: new[] { "Underlying", "Expiry", "Right", "Strike", "Date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BacktestDataLoad_Underlying_FirstDate",
                table: "BacktestDataLoad",
                columns: new[] { "Underlying", "FirstDate" });

            migrationBuilder.CreateIndex(
                name: "IX_BacktestDividend_Underlying_ExDate",
                table: "BacktestDividend",
                columns: new[] { "Underlying", "ExDate" },
                unique: true);
        }
    }
}
