using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MarqSpec.WheelStrategyDashboard.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ScanScheduleState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ScanScheduleState",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Paused = table.Column<bool>(type: "boolean", nullable: false),
                    FilterJson = table.Column<string>(type: "jsonb", nullable: true),
                    FilterPinnedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScanScheduleState", x => x.Id);
                    table.CheckConstraint("CK_ScanScheduleState_OneRow", "\"Id\" = 1");
                });

            // The schedule repeated the newest run's filter; pinning that one keeps it doing so (D-29).
            migrationBuilder.Sql(
                """
                INSERT INTO "ScanScheduleState" ("Id", "Paused", "FilterJson", "FilterPinnedAt", "ChangedAt")
                VALUES (1, false, (SELECT "FilterJson" FROM "ScanRun" ORDER BY "StartedAt" DESC, "Id" DESC LIMIT 1), NULL, now());
                UPDATE "ScanScheduleState" SET "FilterPinnedAt" = "ChangedAt" WHERE "FilterJson" IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ScanScheduleState");
        }
    }
}
