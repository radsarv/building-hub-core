using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class BotManagers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Conversation_ClaimMethod",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Conversation_Step",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.RenameColumn(
                name: "ClaimUpdateId",
                schema: "Messaging",
                table: "Conversation",
                newName: "FormUpdateId");

            migrationBuilder.RenameColumn(
                name: "ClaimTenantId",
                schema: "Messaging",
                table: "Conversation",
                newName: "FormTenantId");

            migrationBuilder.RenameColumn(
                name: "ClaimTenureId",
                schema: "Messaging",
                table: "Conversation",
                newName: "FormSubjectId");

            migrationBuilder.RenameColumn(
                name: "ClaimRials",
                schema: "Messaging",
                table: "Conversation",
                newName: "FormRials");

            migrationBuilder.RenameColumn(
                name: "ClaimReceiptText",
                schema: "Messaging",
                table: "Conversation",
                newName: "FormReceiptText");

            migrationBuilder.RenameColumn(
                name: "ClaimReceiptFileId",
                schema: "Messaging",
                table: "Conversation",
                newName: "FormReceiptFileId");

            migrationBuilder.RenameColumn(
                name: "ClaimPaidOn",
                schema: "Messaging",
                table: "Conversation",
                newName: "FormDate");

            migrationBuilder.RenameColumn(
                name: "ClaimMethod",
                schema: "Messaging",
                table: "Conversation",
                newName: "FormMethod");

            migrationBuilder.AddColumn<string>(
                name: "Form",
                schema: "Messaging",
                table: "Conversation",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FormFund",
                schema: "Messaging",
                table: "Conversation",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FormMoneyAccount",
                schema: "Messaging",
                table: "Conversation",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FormPayee",
                schema: "Messaging",
                table: "Conversation",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FormText",
                schema: "Messaging",
                table: "Conversation",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Conversation_Form",
                schema: "Messaging",
                table: "Conversation",
                sql: "\"Form\" IS NULL OR \"Form\" IN ('Claim', 'Correction', 'Rejection', 'Expense', 'CashPayment', 'OtherIncome')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Conversation_FormFund",
                schema: "Messaging",
                table: "Conversation",
                sql: "\"FormFund\" IS NULL OR \"FormFund\" IN ('Owner', 'ResidentOperating', 'Reserve', 'ShortfallCoverage')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Conversation_FormMethod",
                schema: "Messaging",
                table: "Conversation",
                sql: "\"FormMethod\" IS NULL OR \"FormMethod\" IN ('BankTransfer', 'Card', 'Cash')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Conversation_FormMoneyAccount",
                schema: "Messaging",
                table: "Conversation",
                sql: "\"FormMoneyAccount\" IS NULL OR \"FormMoneyAccount\" IN ('Bank', 'CashBox', 'Manager')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Conversation_Step",
                schema: "Messaging",
                table: "Conversation",
                sql: "\"Step\" IN ('Idle', 'AwaitingFirstName', 'AwaitingLastName', 'AwaitingTotp', 'AwaitingMergeConfirmation', 'AwaitingNewFirstName', 'AwaitingNewLastName', 'AwaitingNameConfirmation', 'AwaitingStepUp', 'AwaitingPayer', 'AwaitingAmount', 'AwaitingDate', 'AwaitingMethod', 'AwaitingFund', 'AwaitingPayee', 'AwaitingDescription', 'AwaitingReason', 'AwaitingMoneyAccount', 'AwaitingReceipt', 'AwaitingConfirmation')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Conversation_Form",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Conversation_FormFund",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Conversation_FormMethod",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Conversation_FormMoneyAccount",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Conversation_Step",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "Form",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "FormFund",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "FormMoneyAccount",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "FormPayee",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.DropColumn(
                name: "FormText",
                schema: "Messaging",
                table: "Conversation");

            migrationBuilder.RenameColumn(
                name: "FormUpdateId",
                schema: "Messaging",
                table: "Conversation",
                newName: "ClaimUpdateId");

            migrationBuilder.RenameColumn(
                name: "FormTenantId",
                schema: "Messaging",
                table: "Conversation",
                newName: "ClaimTenantId");

            migrationBuilder.RenameColumn(
                name: "FormSubjectId",
                schema: "Messaging",
                table: "Conversation",
                newName: "ClaimTenureId");

            migrationBuilder.RenameColumn(
                name: "FormRials",
                schema: "Messaging",
                table: "Conversation",
                newName: "ClaimRials");

            migrationBuilder.RenameColumn(
                name: "FormReceiptText",
                schema: "Messaging",
                table: "Conversation",
                newName: "ClaimReceiptText");

            migrationBuilder.RenameColumn(
                name: "FormReceiptFileId",
                schema: "Messaging",
                table: "Conversation",
                newName: "ClaimReceiptFileId");

            migrationBuilder.RenameColumn(
                name: "FormMethod",
                schema: "Messaging",
                table: "Conversation",
                newName: "ClaimMethod");

            migrationBuilder.RenameColumn(
                name: "FormDate",
                schema: "Messaging",
                table: "Conversation",
                newName: "ClaimPaidOn");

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
    }
}
