using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class DebtWriteOffs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Obligation_Cancelled",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JournalEntry_Kind",
                schema: "Ledger",
                table: "JournalEntry");

            migrationBuilder.AddColumn<bool>(
                name: "IsDeactivated",
                schema: "Charges",
                table: "Obligation",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "WrittenOffAmount",
                schema: "Charges",
                table: "Obligation",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "DebtStatusChange",
                schema: "Payments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    TenureId = table.Column<long>(type: "bigint", nullable: false),
                    ChargeId = table.Column<long>(type: "bigint", nullable: true),
                    OpeningDebtId = table.Column<long>(type: "bigint", nullable: true),
                    Action = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ByUserId = table.Column<long>(type: "bigint", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: true),
                    ModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DebtStatusChange", x => x.Id);
                    table.UniqueConstraint("AK_DebtStatusChange_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_DebtStatusChange_Action", "\"Action\" IN ('Deactivated', 'Reactivated')");
                    table.CheckConstraint("CK_DebtStatusChange_One", "(\"ChargeId\" IS NULL AND \"OpeningDebtId\" IS NOT NULL) OR (\"ChargeId\" IS NOT NULL AND \"OpeningDebtId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_DebtStatusChange_ChargeBatch_TenantId_ChargeId",
                        columns: x => new { x.TenantId, x.ChargeId },
                        principalSchema: "Charges",
                        principalTable: "ChargeBatch",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DebtStatusChange_Obligation_TenantId_OpeningDebtId",
                        columns: x => new { x.TenantId, x.OpeningDebtId },
                        principalSchema: "Charges",
                        principalTable: "Obligation",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DebtStatusChange_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DebtStatusChange_Tenure_TenantId_TenureId",
                        columns: x => new { x.TenantId, x.TenureId },
                        principalSchema: "People",
                        principalTable: "Tenure",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WriteOff",
                schema: "Payments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    TenureId = table.Column<long>(type: "bigint", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    JournalEntryId = table.Column<long>(type: "bigint", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: true),
                    ModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WriteOff", x => x.Id);
                    table.UniqueConstraint("AK_WriteOff_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_WriteOff_JournalEntry_TenantId_JournalEntryId",
                        columns: x => new { x.TenantId, x.JournalEntryId },
                        principalSchema: "Ledger",
                        principalTable: "JournalEntry",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WriteOff_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WriteOff_Tenure_TenantId_TenureId",
                        columns: x => new { x.TenantId, x.TenureId },
                        principalSchema: "People",
                        principalTable: "Tenure",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WriteOffPart",
                schema: "Payments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    WriteOffId = table.Column<long>(type: "bigint", nullable: false),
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
                    table.PrimaryKey("PK_WriteOffPart", x => x.Id);
                    table.UniqueConstraint("AK_WriteOffPart_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_WriteOffPart_Amount", "\"Amount\" > 0");
                    table.ForeignKey(
                        name: "FK_WriteOffPart_Obligation_TenantId_ObligationId",
                        columns: x => new { x.TenantId, x.ObligationId },
                        principalSchema: "Charges",
                        principalTable: "Obligation",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WriteOffPart_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WriteOffPart_WriteOff_TenantId_WriteOffId",
                        columns: x => new { x.TenantId, x.WriteOffId },
                        principalSchema: "Payments",
                        principalTable: "WriteOff",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Obligation_Cancelled",
                schema: "Charges",
                table: "Obligation",
                sql: "\"IsCancelled\" = 'false' OR (\"PaidAmount\" = 0 AND \"WrittenOffAmount\" = 0)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Obligation_WrittenOffAmount",
                schema: "Charges",
                table: "Obligation",
                sql: "\"WrittenOffAmount\" >= 0 AND \"PaidAmount\" + \"WrittenOffAmount\" <= \"Amount\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_JournalEntry_Kind",
                schema: "Ledger",
                table: "JournalEntry",
                sql: "\"Kind\" IN ('Charge', 'Payment', 'Expense', 'CashDeposit', 'Adjusting', 'Reversal', 'YearClose', 'OtherIncome', 'Reimbursement', 'FundTransfer', 'AccountTransfer', 'Opening', 'CreditApplication', 'Refund', 'CreditTransfer', 'WriteOff')");

            migrationBuilder.CreateIndex(
                name: "IX_DebtStatusChange_TenantId_ChargeId",
                schema: "Payments",
                table: "DebtStatusChange",
                columns: new[] { "TenantId", "ChargeId" });

            migrationBuilder.CreateIndex(
                name: "IX_DebtStatusChange_TenantId_OpeningDebtId",
                schema: "Payments",
                table: "DebtStatusChange",
                columns: new[] { "TenantId", "OpeningDebtId" });

            migrationBuilder.CreateIndex(
                name: "IX_DebtStatusChange_TenantId_TenureId",
                schema: "Payments",
                table: "DebtStatusChange",
                columns: new[] { "TenantId", "TenureId" });

            migrationBuilder.CreateIndex(
                name: "IX_WriteOff_JournalEntryId",
                schema: "Payments",
                table: "WriteOff",
                columns: new[] { "TenantId", "JournalEntryId" },
                unique: true,
                filter: "\"JournalEntryId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WriteOff_TenantId_TenureId",
                schema: "Payments",
                table: "WriteOff",
                columns: new[] { "TenantId", "TenureId" });

            migrationBuilder.CreateIndex(
                name: "IX_WriteOffPart_Obligation",
                schema: "Payments",
                table: "WriteOffPart",
                columns: new[] { "TenantId", "WriteOffId", "ObligationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WriteOffPart_TenantId_ObligationId",
                schema: "Payments",
                table: "WriteOffPart",
                columns: new[] { "TenantId", "ObligationId" });

            migrationBuilder.Sql(DebtWriteOffsSql.Up);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DebtStatusChange",
                schema: "Payments");

            migrationBuilder.DropTable(
                name: "WriteOffPart",
                schema: "Payments");

            migrationBuilder.DropTable(
                name: "WriteOff",
                schema: "Payments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Obligation_Cancelled",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Obligation_WrittenOffAmount",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JournalEntry_Kind",
                schema: "Ledger",
                table: "JournalEntry");

            migrationBuilder.DropColumn(
                name: "IsDeactivated",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.DropColumn(
                name: "WrittenOffAmount",
                schema: "Charges",
                table: "Obligation");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Obligation_Cancelled",
                schema: "Charges",
                table: "Obligation",
                sql: "\"IsCancelled\" = 'false' OR \"PaidAmount\" = 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_JournalEntry_Kind",
                schema: "Ledger",
                table: "JournalEntry",
                sql: "\"Kind\" IN ('Charge', 'Payment', 'Expense', 'CashDeposit', 'Adjusting', 'Reversal', 'YearClose', 'OtherIncome', 'Reimbursement', 'FundTransfer', 'AccountTransfer', 'Opening', 'CreditApplication', 'Refund', 'CreditTransfer')");

            migrationBuilder.Sql(DebtWriteOffsSql.Down);
        }
    }
}
