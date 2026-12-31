using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class BuildingReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "MembersSeeOverdue",
                schema: "Rules",
                table: "RuleVersion",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "MembersSeeAllBlocks",
                schema: "Building",
                table: "Building",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "CK_RuleVersion_MembersSeeOverdue",
                schema: "Rules",
                table: "RuleVersion",
                sql: "\"SplitMethod\" IS NULL OR \"MembersSeeOverdue\" = 'false'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_RuleVersion_MembersSeeOverdue",
                schema: "Rules",
                table: "RuleVersion");

            migrationBuilder.DropColumn(
                name: "MembersSeeOverdue",
                schema: "Rules",
                table: "RuleVersion");

            migrationBuilder.DropColumn(
                name: "MembersSeeAllBlocks",
                schema: "Building",
                table: "Building");
        }
    }
}
