using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class DebtMoves : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Obligation_Line",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropIndex(
                name: "IX_Obligation_Opening",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Obligation_Cancelled",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JournalEntry_Kind",
                schema: "Ledger",
                table: "JournalEntry");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DebtStatusChange_One",
                schema: "Payments",
                table: "DebtStatusChange");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ClaimedDebt_One",
                schema: "Payments",
                table: "ClaimedDebt");

            migrationBuilder.AddColumn<long>(
                name: "FirstTenureId",
                schema: "Charges",
                table: "Obligation",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MoveId",
                schema: "Charges",
                table: "Obligation",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MovedAmount",
                schema: "Charges",
                table: "Obligation",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "MovedFromId",
                schema: "Charges",
                table: "Obligation",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MoveId",
                schema: "Payments",
                table: "DebtStatusChange",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MoveId",
                schema: "Payments",
                table: "ClaimedDebt",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DebtMove",
                schema: "Payments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    FromTenureId = table.Column<long>(type: "bigint", nullable: false),
                    AskedTenureId = table.Column<long>(type: "bigint", nullable: true),
                    ToTenureId = table.Column<long>(type: "bigint", nullable: true),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    MadeByUserId = table.Column<long>(type: "bigint", nullable: false),
                    MadeAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EndedByUserId = table.Column<long>(type: "bigint", nullable: true),
                    EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    IsAnswerRecorded = table.Column<bool>(type: "boolean", nullable: false),
                    EndNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    AnswerFileId = table.Column<long>(type: "bigint", nullable: true),
                    MovedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    JournalEntryId = table.Column<long>(type: "bigint", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: true),
                    ModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DebtMove", x => x.Id);
                    table.UniqueConstraint("AK_DebtMove_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_DebtMove_Asked", "(\"Status\" = 'ToOwner' AND \"AskedTenureId\" IS NULL) OR (\"Status\" <> 'ToOwner' AND \"AskedTenureId\" IS NOT NULL)");
                    table.CheckConstraint("CK_DebtMove_Ended", "(\"Status\" IN ('Offered', 'ToOwner') AND \"EndedAt\" IS NULL AND \"EndedByUserId\" IS NULL) OR (\"Status\" NOT IN ('Offered', 'ToOwner') AND \"EndedAt\" IS NOT NULL AND \"EndedByUserId\" IS NOT NULL)");
                    table.CheckConstraint("CK_DebtMove_Moved", "(\"ToTenureId\" IS NULL AND \"MovedOn\" IS NULL AND \"JournalEntryId\" IS NULL) OR (\"ToTenureId\" IS NOT NULL AND \"MovedOn\" IS NOT NULL AND \"Status\" IN ('Accepted', 'Denied', 'ToOwner'))");
                    table.CheckConstraint("CK_DebtMove_Status", "\"Status\" IN ('Offered', 'Accepted', 'Denied', 'Withdrawn', 'ToOwner')");
                    table.ForeignKey(
                        name: "FK_DebtMove_JournalEntry_TenantId_JournalEntryId",
                        columns: x => new { x.TenantId, x.JournalEntryId },
                        principalSchema: "Ledger",
                        principalTable: "JournalEntry",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DebtMove_StoredFile_AnswerFileId",
                        column: x => x.AnswerFileId,
                        principalSchema: "Files",
                        principalTable: "StoredFile",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DebtMove_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DebtMove_Tenure_TenantId_AskedTenureId",
                        columns: x => new { x.TenantId, x.AskedTenureId },
                        principalSchema: "People",
                        principalTable: "Tenure",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DebtMove_Tenure_TenantId_FromTenureId",
                        columns: x => new { x.TenantId, x.FromTenureId },
                        principalSchema: "People",
                        principalTable: "Tenure",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DebtMove_Tenure_TenantId_ToTenureId",
                        columns: x => new { x.TenantId, x.ToTenureId },
                        principalSchema: "People",
                        principalTable: "Tenure",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DebtMovePart",
                schema: "Payments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    MoveId = table.Column<long>(type: "bigint", nullable: false),
                    ObligationId = table.Column<long>(type: "bigint", nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: true),
                    ModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DebtMovePart", x => x.Id);
                    table.UniqueConstraint("AK_DebtMovePart_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_DebtMovePart_Amount", "\"Amount\" > 0");
                    table.ForeignKey(
                        name: "FK_DebtMovePart_DebtMove_TenantId_MoveId",
                        columns: x => new { x.TenantId, x.MoveId },
                        principalSchema: "Payments",
                        principalTable: "DebtMove",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DebtMovePart_Obligation_TenantId_ObligationId",
                        columns: x => new { x.TenantId, x.ObligationId },
                        principalSchema: "Charges",
                        principalTable: "Obligation",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DebtMovePart_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Obligation_Line",
                schema: "Charges",
                table: "Obligation",
                columns: new[] { "TenantId", "ChargeLineId", "TenureId", "Kind" },
                unique: true,
                filter: "\"ChargeLineId\" IS NOT NULL AND \"MoveId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Obligation_Move",
                schema: "Charges",
                table: "Obligation",
                columns: new[] { "TenantId", "MoveId", "MovedFromId" },
                unique: true,
                filter: "\"MoveId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Obligation_Opening",
                schema: "Charges",
                table: "Obligation",
                columns: new[] { "TenantId", "TenureId", "Fund" },
                unique: true,
                filter: "\"Kind\" = 'Opening' AND \"IsCancelled\" = 'false' AND \"MoveId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Obligation_TenantId_FirstTenureId",
                schema: "Charges",
                table: "Obligation",
                columns: new[] { "TenantId", "FirstTenureId" });

            migrationBuilder.CreateIndex(
                name: "IX_Obligation_TenantId_MovedFromId",
                schema: "Charges",
                table: "Obligation",
                columns: new[] { "TenantId", "MovedFromId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Obligation_Cancelled",
                schema: "Charges",
                table: "Obligation",
                sql: "\"IsCancelled\" = 'false' OR (\"PaidAmount\" = 0 AND \"WrittenOffAmount\" = 0 AND \"MovedAmount\" = 0)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Obligation_Moved",
                schema: "Charges",
                table: "Obligation",
                sql: "(\"MoveId\" IS NULL AND \"MovedFromId\" IS NULL AND \"FirstTenureId\" IS NULL) OR (\"MoveId\" IS NOT NULL AND \"MovedFromId\" IS NOT NULL AND \"FirstTenureId\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Obligation_MovedAmount",
                schema: "Charges",
                table: "Obligation",
                sql: "\"MovedAmount\" >= 0 AND \"PaidAmount\" + \"WrittenOffAmount\" + \"MovedAmount\" <= \"Amount\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_JournalEntry_Kind",
                schema: "Ledger",
                table: "JournalEntry",
                sql: "\"Kind\" IN ('Charge', 'Payment', 'Expense', 'CashDeposit', 'Adjusting', 'Reversal', 'YearClose', 'OtherIncome', 'Reimbursement', 'FundTransfer', 'AccountTransfer', 'Opening', 'CreditApplication', 'Refund', 'CreditTransfer', 'WriteOff', 'DebtMove')");

            migrationBuilder.CreateIndex(
                name: "IX_DebtStatusChange_TenantId_MoveId",
                schema: "Payments",
                table: "DebtStatusChange",
                columns: new[] { "TenantId", "MoveId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_DebtStatusChange_One",
                schema: "Payments",
                table: "DebtStatusChange",
                sql: "(\"ChargeId\" IS NULL AND \"OpeningDebtId\" IS NOT NULL AND \"MoveId\" IS NULL) OR (\"ChargeId\" IS NOT NULL AND \"OpeningDebtId\" IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_ClaimedDebt_TenantId_MoveId",
                schema: "Payments",
                table: "ClaimedDebt",
                columns: new[] { "TenantId", "MoveId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_ClaimedDebt_One",
                schema: "Payments",
                table: "ClaimedDebt",
                sql: "(\"ChargeId\" IS NULL AND \"OpeningDebtId\" IS NOT NULL AND \"MoveId\" IS NULL) OR (\"ChargeId\" IS NOT NULL AND \"OpeningDebtId\" IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_DebtMove_AnswerFileId",
                schema: "Payments",
                table: "DebtMove",
                column: "AnswerFileId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DebtMove_JournalEntryId",
                schema: "Payments",
                table: "DebtMove",
                columns: new[] { "TenantId", "JournalEntryId" },
                unique: true,
                filter: "\"JournalEntryId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DebtMove_Offered",
                schema: "Payments",
                table: "DebtMove",
                columns: new[] { "TenantId", "FromTenureId", "Status" },
                unique: true,
                filter: "\"Status\" = 'Offered'");

            migrationBuilder.CreateIndex(
                name: "IX_DebtMove_TenantId_AskedTenureId",
                schema: "Payments",
                table: "DebtMove",
                columns: new[] { "TenantId", "AskedTenureId" });

            migrationBuilder.CreateIndex(
                name: "IX_DebtMove_TenantId_FromTenureId",
                schema: "Payments",
                table: "DebtMove",
                columns: new[] { "TenantId", "FromTenureId" });

            migrationBuilder.CreateIndex(
                name: "IX_DebtMove_TenantId_ToTenureId",
                schema: "Payments",
                table: "DebtMove",
                columns: new[] { "TenantId", "ToTenureId" });

            migrationBuilder.CreateIndex(
                name: "IX_DebtMovePart_Obligation",
                schema: "Payments",
                table: "DebtMovePart",
                columns: new[] { "TenantId", "MoveId", "ObligationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DebtMovePart_TenantId_ObligationId",
                schema: "Payments",
                table: "DebtMovePart",
                columns: new[] { "TenantId", "ObligationId" });

            migrationBuilder.AddForeignKey(
                name: "FK_ClaimedDebt_DebtMove_TenantId_MoveId",
                schema: "Payments",
                table: "ClaimedDebt",
                columns: new[] { "TenantId", "MoveId" },
                principalSchema: "Payments",
                principalTable: "DebtMove",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_DebtStatusChange_DebtMove_TenantId_MoveId",
                schema: "Payments",
                table: "DebtStatusChange",
                columns: new[] { "TenantId", "MoveId" },
                principalSchema: "Payments",
                principalTable: "DebtMove",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Obligation_DebtMove_TenantId_MoveId",
                schema: "Charges",
                table: "Obligation",
                columns: new[] { "TenantId", "MoveId" },
                principalSchema: "Payments",
                principalTable: "DebtMove",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Obligation_Obligation_TenantId_MovedFromId",
                schema: "Charges",
                table: "Obligation",
                columns: new[] { "TenantId", "MovedFromId" },
                principalSchema: "Charges",
                principalTable: "Obligation",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Obligation_Tenure_TenantId_FirstTenureId",
                schema: "Charges",
                table: "Obligation",
                columns: new[] { "TenantId", "FirstTenureId" },
                principalSchema: "People",
                principalTable: "Tenure",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql(DebtMovesSql.Up);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ClaimedDebt_DebtMove_TenantId_MoveId",
                schema: "Payments",
                table: "ClaimedDebt");

            migrationBuilder.DropForeignKey(
                name: "FK_DebtStatusChange_DebtMove_TenantId_MoveId",
                schema: "Payments",
                table: "DebtStatusChange");

            migrationBuilder.DropForeignKey(
                name: "FK_Obligation_DebtMove_TenantId_MoveId",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropForeignKey(
                name: "FK_Obligation_Obligation_TenantId_MovedFromId",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropForeignKey(
                name: "FK_Obligation_Tenure_TenantId_FirstTenureId",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropTable(
                name: "DebtMovePart",
                schema: "Payments");

            migrationBuilder.DropTable(
                name: "DebtMove",
                schema: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Obligation_Line",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropIndex(
                name: "IX_Obligation_Move",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropIndex(
                name: "IX_Obligation_Opening",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropIndex(
                name: "IX_Obligation_TenantId_FirstTenureId",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropIndex(
                name: "IX_Obligation_TenantId_MovedFromId",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Obligation_Cancelled",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Obligation_Moved",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Obligation_MovedAmount",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JournalEntry_Kind",
                schema: "Ledger",
                table: "JournalEntry");

            migrationBuilder.DropIndex(
                name: "IX_DebtStatusChange_TenantId_MoveId",
                schema: "Payments",
                table: "DebtStatusChange");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DebtStatusChange_One",
                schema: "Payments",
                table: "DebtStatusChange");

            migrationBuilder.DropIndex(
                name: "IX_ClaimedDebt_TenantId_MoveId",
                schema: "Payments",
                table: "ClaimedDebt");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ClaimedDebt_One",
                schema: "Payments",
                table: "ClaimedDebt");

            migrationBuilder.DropColumn(
                name: "FirstTenureId",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropColumn(
                name: "MoveId",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropColumn(
                name: "MovedAmount",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropColumn(
                name: "MovedFromId",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropColumn(
                name: "MoveId",
                schema: "Payments",
                table: "DebtStatusChange");

            migrationBuilder.DropColumn(
                name: "MoveId",
                schema: "Payments",
                table: "ClaimedDebt");

            migrationBuilder.CreateIndex(
                name: "IX_Obligation_Line",
                schema: "Charges",
                table: "Obligation",
                columns: new[] { "TenantId", "ChargeLineId", "TenureId", "Kind" },
                unique: true,
                filter: "\"ChargeLineId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Obligation_Opening",
                schema: "Charges",
                table: "Obligation",
                columns: new[] { "TenantId", "TenureId", "Fund" },
                unique: true,
                filter: "\"Kind\" = 'Opening' AND \"IsCancelled\" = 'false'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Obligation_Cancelled",
                schema: "Charges",
                table: "Obligation",
                sql: "\"IsCancelled\" = 'false' OR (\"PaidAmount\" = 0 AND \"WrittenOffAmount\" = 0)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_JournalEntry_Kind",
                schema: "Ledger",
                table: "JournalEntry",
                sql: "\"Kind\" IN ('Charge', 'Payment', 'Expense', 'CashDeposit', 'Adjusting', 'Reversal', 'YearClose', 'OtherIncome', 'Reimbursement', 'FundTransfer', 'AccountTransfer', 'Opening', 'CreditApplication', 'Refund', 'CreditTransfer', 'WriteOff')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DebtStatusChange_One",
                schema: "Payments",
                table: "DebtStatusChange",
                sql: "(\"ChargeId\" IS NULL AND \"OpeningDebtId\" IS NOT NULL) OR (\"ChargeId\" IS NOT NULL AND \"OpeningDebtId\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ClaimedDebt_One",
                schema: "Payments",
                table: "ClaimedDebt",
                sql: "(\"ChargeId\" IS NULL AND \"OpeningDebtId\" IS NOT NULL) OR (\"ChargeId\" IS NOT NULL AND \"OpeningDebtId\" IS NULL)");

            migrationBuilder.Sql(DebtMovesSql.Down);
        }
    }
}
