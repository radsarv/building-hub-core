using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class BotResidents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Conversation_Step",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.AddColumn<bool>(
                name: "WantsNotices",
                schema: "Messaging",
                table: "MessengerAccount",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "ClaimMethod",
                schema: "Messaging",
                table: "Conversation",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ClaimPaidOn",
                schema: "Messaging",
                table: "Conversation",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ClaimReceiptFileId",
                schema: "Messaging",
                table: "Conversation",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClaimReceiptText",
                schema: "Messaging",
                table: "Conversation",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ClaimRials",
                schema: "Messaging",
                table: "Conversation",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ClaimTenantId",
                schema: "Messaging",
                table: "Conversation",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ClaimTenureId",
                schema: "Messaging",
                table: "Conversation",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ClaimUpdateId",
                schema: "Messaging",
                table: "Conversation",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Conversation_ClaimMethod",
                schema: "Messaging",
                table: "Conversation",
                sql: "\"ClaimMethod\" IS NULL OR \"ClaimMethod\" IN ('BankTransfer', 'Card', 'Cash')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Conversation_Step",
                schema: "Messaging",
                table: "Conversation",
                sql: "\"Step\" IN ('Idle', 'AwaitingFirstName', 'AwaitingLastName', 'AwaitingTotp', 'AwaitingMergeConfirmation', 'AwaitingNewFirstName', 'AwaitingNewLastName', 'AwaitingNameConfirmation', 'AwaitingStepUp', 'AwaitingClaimAmount', 'AwaitingClaimDate', 'AwaitingClaimMethod', 'AwaitingClaimReceipt', 'AwaitingClaimConfirmation')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Conversation_ClaimMethod",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Conversation_Step",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "WantsNotices",
                schema: "Messaging",
                table: "MessengerAccount");

            migrationBuilder.DropColumn(
                name: "ClaimMethod",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "ClaimPaidOn",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "ClaimReceiptFileId",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "ClaimReceiptText",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "ClaimRials",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "ClaimTenantId",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "ClaimTenureId",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "ClaimUpdateId",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Conversation_Step",
                schema: "Messaging",
                table: "Conversation",
                sql: "\"Step\" IN ('Idle', 'AwaitingFirstName', 'AwaitingLastName', 'AwaitingTotp', 'AwaitingMergeConfirmation', 'AwaitingNewFirstName', 'AwaitingNewLastName', 'AwaitingNameConfirmation', 'AwaitingStepUp')");
        }
    }
}
