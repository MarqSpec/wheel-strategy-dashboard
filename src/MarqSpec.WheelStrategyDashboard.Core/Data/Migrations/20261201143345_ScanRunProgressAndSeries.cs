using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MarqSpec.WheelStrategyDashboard.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ScanRunProgressAndSeries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StopReason",
                table: "ScanRun",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TickersRead",
                table: "ScanRun",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "UniverseSize",
                table: "ScanRun",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ClosesJson",
                table: "ScanCandidate",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");

            migrationBuilder.AddColumn<string>(
                name: "LiquidityJson",
                table: "ScanCandidate",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "StopReason",
                table: "ScanRun");

            migrationBuilder.DropColumn(
                name: "TickersRead",
                table: "ScanRun");

            migrationBuilder.DropColumn(
                name: "UniverseSize",
                table: "ScanRun");

            migrationBuilder.DropColumn(
                name: "ClosesJson",
                table: "ScanCandidate");

            migrationBuilder.DropColumn(
                name: "LiquidityJson",
                table: "ScanCandidate");
        }
    }
}
