using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MarqSpec.WheelStrategyDashboard.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ScanRunFreshness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Freshness",
                table: "ScanRun",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "QuotedAt",
                table: "ScanRun",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Freshness",
                table: "ScanRun");

            migrationBuilder.DropColumn(
                name: "QuotedAt",
                table: "ScanRun");
        }
    }
}
