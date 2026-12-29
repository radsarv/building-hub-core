using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class BotIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Conversation_Step",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AccessCode_Purpose",
                schema: "Access",
                table: "AccessCode");

            migrationBuilder.AddColumn<int>(
                name: "StepUpMinutes",
                schema: "System",
                table: "PlatformSettings",
                type: "integer",
                nullable: false,
                defaultValue: 15);

            migrationBuilder.AddColumn<string>(
                name: "Handle",
                schema: "Messaging",
                table: "MessengerAccount",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TotpAt",
                schema: "Messaging",
                table: "MessengerAccount",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastName",
                schema: "Messaging",
                table: "Conversation",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PendingData",
                schema: "Messaging",
                table: "Conversation",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NameChangedAt",
                schema: "People",
                table: "BuildingParty",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NameRequestedAt",
                schema: "People",
                table: "BuildingParty",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PreviousName",
                schema: "People",
                table: "BuildingParty",
                type: "character varying(101)",
                maxLength: 101,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_PlatformSettings_StepUpMinutes",
                schema: "System",
                table: "PlatformSettings",
                sql: "\"StepUpMinutes\" BETWEEN 0 AND 60");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Conversation_Step",
                schema: "Messaging",
                table: "Conversation",
                sql: "\"Step\" IN ('Idle', 'AwaitingFirstName', 'AwaitingLastName', 'AwaitingTotp', 'AwaitingMergeConfirmation', 'AwaitingNewFirstName', 'AwaitingNewLastName', 'AwaitingNameConfirmation', 'AwaitingStepUp')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AccessCode_Purpose",
                schema: "Access",
                table: "AccessCode",
                sql: "\"Purpose\" IN ('PasswordReset', 'MessengerLink')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PlatformSettings_StepUpMinutes",
                schema: "System",
                table: "PlatformSettings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Conversation_Step",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AccessCode_Purpose",
                schema: "Access",
                table: "AccessCode");

            migrationBuilder.DropColumn(
                name: "StepUpMinutes",
                schema: "System",
                table: "PlatformSettings");

            migrationBuilder.DropColumn(
                name: "Handle",
                schema: "Messaging",
                table: "MessengerAccount");

            migrationBuilder.DropColumn(
                name: "TotpAt",
                schema: "Messaging",
                table: "MessengerAccount");

            migrationBuilder.DropColumn(
                name: "LastName",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "PendingData",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "NameChangedAt",
                schema: "People",
                table: "BuildingParty");

            migrationBuilder.DropColumn(
                name: "NameRequestedAt",
                schema: "People",
                table: "BuildingParty");

            migrationBuilder.DropColumn(
                name: "PreviousName",
                schema: "People",
                table: "BuildingParty");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Conversation_Step",
                schema: "Messaging",
                table: "Conversation",
                sql: "\"Step\" IN ('Idle', 'AwaitingFirstName', 'AwaitingLastName', 'AwaitingTotp', 'AwaitingMergeConfirmation')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AccessCode_Purpose",
                schema: "Access",
                table: "AccessCode",
                sql: "\"Purpose\" IN ('PasswordReset')");
        }
    }
}
