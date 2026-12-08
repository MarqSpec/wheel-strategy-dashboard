using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MarqSpec.WheelStrategyDashboard.Core.Data.Migrations
{
    /// <summary>
    /// D-30: each saved rule set becomes version 1 of its own set, drawn from a new sequence; a name is no longer
    /// unique across versions. Down fails once a set has a second version, since two rows then share a name.
    /// </summary>
    public partial class RuleSetVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SavedRuleSet_Name",
                table: "SavedRuleSet");

            migrationBuilder.CreateSequence(
                name: "SavedRuleSetSetId");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ArchivedAt",
                table: "SavedRuleSet",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SetId",
                table: "SavedRuleSet",
                type: "bigint",
                nullable: false,
                defaultValueSql: "nextval('\"SavedRuleSetSetId\"')");

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "SavedRuleSet",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateIndex(
                name: "IX_SavedRuleSet_Name",
                table: "SavedRuleSet",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_SavedRuleSet_SetId_Version",
                table: "SavedRuleSet",
                columns: new[] { "SetId", "Version" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SavedRuleSet_Version",
                table: "SavedRuleSet",
                sql: "\"Version\" >= 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SavedRuleSet_Name",
                table: "SavedRuleSet");

            migrationBuilder.DropIndex(
                name: "IX_SavedRuleSet_SetId_Version",
                table: "SavedRuleSet");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SavedRuleSet_Version",
                table: "SavedRuleSet");

            migrationBuilder.DropColumn(
                name: "ArchivedAt",
                table: "SavedRuleSet");

            migrationBuilder.DropColumn(
                name: "SetId",
                table: "SavedRuleSet");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "SavedRuleSet");

            migrationBuilder.DropSequence(
                name: "SavedRuleSetSetId");

            migrationBuilder.CreateIndex(
                name: "IX_SavedRuleSet_Name",
                table: "SavedRuleSet",
                column: "Name",
                unique: true);
        }
    }
}
