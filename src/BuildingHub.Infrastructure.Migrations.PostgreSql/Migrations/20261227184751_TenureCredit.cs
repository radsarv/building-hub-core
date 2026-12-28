using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class TenureCredit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_JournalEntry_Kind",
                schema: "Ledger",
                table: "JournalEntry");

            migrationBuilder.CreateTable(
                name: "CreditApplication",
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
                    table.PrimaryKey("PK_CreditApplication", x => x.Id);
                    table.UniqueConstraint("AK_CreditApplication_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_CreditApplication_JournalEntry_TenantId_JournalEntryId",
                        columns: x => new { x.TenantId, x.JournalEntryId },
                        principalSchema: "Ledger",
                        principalTable: "JournalEntry",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CreditApplication_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CreditApplication_Tenure_TenantId_TenureId",
                        columns: x => new { x.TenantId, x.TenureId },
                        principalSchema: "People",
                        principalTable: "Tenure",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CreditTransfer",
                schema: "Payments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    FromTenureId = table.Column<long>(type: "bigint", nullable: false),
                    ToTenureId = table.Column<long>(type: "bigint", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    FromFund = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ToFund = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    JournalEntryId = table.Column<long>(type: "bigint", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: true),
                    ModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CreditTransfer", x => x.Id);
                    table.UniqueConstraint("AK_CreditTransfer_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_CreditTransfer_Amount", "\"Amount\" > 0");
                    table.CheckConstraint("CK_CreditTransfer_FromFund", "\"FromFund\" IN ('Owner', 'ResidentOperating', 'Reserve', 'ShortfallCoverage')");
                    table.CheckConstraint("CK_CreditTransfer_Tenures", "\"FromTenureId\" <> \"ToTenureId\"");
                    table.CheckConstraint("CK_CreditTransfer_ToFund", "\"ToFund\" IN ('Owner', 'ResidentOperating', 'Reserve', 'ShortfallCoverage')");
                    table.ForeignKey(
                        name: "FK_CreditTransfer_JournalEntry_TenantId_JournalEntryId",
                        columns: x => new { x.TenantId, x.JournalEntryId },
                        principalSchema: "Ledger",
                        principalTable: "JournalEntry",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CreditTransfer_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CreditTransfer_Tenure_TenantId_FromTenureId",
                        columns: x => new { x.TenantId, x.FromTenureId },
                        principalSchema: "People",
                        principalTable: "Tenure",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CreditTransfer_Tenure_TenantId_ToTenureId",
                        columns: x => new { x.TenantId, x.ToTenureId },
                        principalSchema: "People",
                        principalTable: "Tenure",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Refund",
                schema: "Payments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    TenureId = table.Column<long>(type: "bigint", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Fund = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    PaidFrom = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    FileId = table.Column<long>(type: "bigint", nullable: true),
                    JournalEntryId = table.Column<long>(type: "bigint", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: true),
                    ModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Refund", x => x.Id);
                    table.UniqueConstraint("AK_Refund_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_Refund_Amount", "\"Amount\" > 0");
                    table.CheckConstraint("CK_Refund_Fund", "\"Fund\" IN ('Owner', 'ResidentOperating', 'Reserve', 'ShortfallCoverage')");
                    table.CheckConstraint("CK_Refund_PaidFrom", "\"PaidFrom\" IN ('Bank', 'CashBox')");
                    table.ForeignKey(
                        name: "FK_Refund_JournalEntry_TenantId_JournalEntryId",
                        columns: x => new { x.TenantId, x.JournalEntryId },
                        principalSchema: "Ledger",
                        principalTable: "JournalEntry",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Refund_StoredFile_FileId",
                        column: x => x.FileId,
                        principalSchema: "Files",
                        principalTable: "StoredFile",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Refund_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Refund_Tenure_TenantId_TenureId",
                        columns: x => new { x.TenantId, x.TenureId },
                        principalSchema: "People",
                        principalTable: "Tenure",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CreditApplicationPart",
                schema: "Payments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    ApplicationId = table.Column<long>(type: "bigint", nullable: false),
                    ObligationId = table.Column<long>(type: "bigint", nullable: false),
                    CreditFund = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: true),
                    ModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CreditApplicationPart", x => x.Id);
                    table.UniqueConstraint("AK_CreditApplicationPart_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_CreditApplicationPart_Amount", "\"Amount\" > 0");
                    table.CheckConstraint("CK_CreditApplicationPart_CreditFund", "\"CreditFund\" IN ('Owner', 'ResidentOperating', 'Reserve', 'ShortfallCoverage')");
                    table.ForeignKey(
                        name: "FK_CreditApplicationPart_CreditApplication_TenantId_Applicatio~",
                        columns: x => new { x.TenantId, x.ApplicationId },
                        principalSchema: "Payments",
                        principalTable: "CreditApplication",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CreditApplicationPart_Obligation_TenantId_ObligationId",
                        columns: x => new { x.TenantId, x.ObligationId },
                        principalSchema: "Charges",
                        principalTable: "Obligation",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CreditApplicationPart_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_JournalEntry_Kind",
                schema: "Ledger",
                table: "JournalEntry",
                sql: "\"Kind\" IN ('Charge', 'Payment', 'Expense', 'CashDeposit', 'Adjusting', 'Reversal', 'YearClose', 'OtherIncome', 'Reimbursement', 'FundTransfer', 'AccountTransfer', 'Opening', 'CreditApplication', 'Refund', 'CreditTransfer')");

            migrationBuilder.CreateIndex(
                name: "IX_CreditApplication_JournalEntryId",
                schema: "Payments",
                table: "CreditApplication",
                columns: new[] { "TenantId", "JournalEntryId" },
                unique: true,
                filter: "\"JournalEntryId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CreditApplication_TenantId_TenureId",
                schema: "Payments",
                table: "CreditApplication",
                columns: new[] { "TenantId", "TenureId" });

            migrationBuilder.CreateIndex(
                name: "IX_CreditApplicationPart_Obligation",
                schema: "Payments",
                table: "CreditApplicationPart",
                columns: new[] { "TenantId", "ApplicationId", "ObligationId", "CreditFund" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CreditApplicationPart_TenantId_ObligationId",
                schema: "Payments",
                table: "CreditApplicationPart",
                columns: new[] { "TenantId", "ObligationId" });

            migrationBuilder.CreateIndex(
                name: "IX_CreditTransfer_JournalEntryId",
                schema: "Payments",
                table: "CreditTransfer",
                columns: new[] { "TenantId", "JournalEntryId" },
                unique: true,
                filter: "\"JournalEntryId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CreditTransfer_TenantId_FromTenureId",
                schema: "Payments",
                table: "CreditTransfer",
                columns: new[] { "TenantId", "FromTenureId" });

            migrationBuilder.CreateIndex(
                name: "IX_CreditTransfer_TenantId_ToTenureId",
                schema: "Payments",
                table: "CreditTransfer",
                columns: new[] { "TenantId", "ToTenureId" });

            migrationBuilder.CreateIndex(
                name: "IX_Refund_FileId",
                schema: "Payments",
                table: "Refund",
                column: "FileId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Refund_JournalEntryId",
                schema: "Payments",
                table: "Refund",
                columns: new[] { "TenantId", "JournalEntryId" },
                unique: true,
                filter: "\"JournalEntryId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Refund_TenantId_TenureId",
                schema: "Payments",
                table: "Refund",
                columns: new[] { "TenantId", "TenureId" });

            migrationBuilder.Sql(TenureCreditSql.Up);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CreditApplicationPart",
                schema: "Payments");

            migrationBuilder.DropTable(
                name: "CreditTransfer",
                schema: "Payments");

            migrationBuilder.DropTable(
                name: "Refund",
                schema: "Payments");

            migrationBuilder.DropTable(
                name: "CreditApplication",
                schema: "Payments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JournalEntry_Kind",
                schema: "Ledger",
                table: "JournalEntry");

            migrationBuilder.AddCheckConstraint(
                name: "CK_JournalEntry_Kind",
                schema: "Ledger",
                table: "JournalEntry",
                sql: "\"Kind\" IN ('Charge', 'Payment', 'Expense', 'CashDeposit', 'Adjusting', 'Reversal', 'YearClose', 'OtherIncome', 'Reimbursement', 'FundTransfer', 'AccountTransfer', 'Opening')");

            migrationBuilder.Sql(TenureCreditSql.Down);
        }
    }
}
