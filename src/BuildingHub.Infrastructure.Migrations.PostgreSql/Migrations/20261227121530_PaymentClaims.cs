using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class PaymentClaims : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ClaimId",
                schema: "Payments",
                table: "Payment",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PaymentClaim",
                schema: "Payments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    TenureId = table.Column<long>(type: "bigint", nullable: false),
                    PaidOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    Method = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ReceiptText = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    ReceiptFileId = table.Column<long>(type: "bigint", nullable: true),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    SentByUserId = table.Column<long>(type: "bigint", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    IsRecordedByManager = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: true),
                    ModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentClaim", x => x.Id);
                    table.UniqueConstraint("AK_PaymentClaim_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_PaymentClaim_Amount", "\"Amount\" > 0");
                    table.CheckConstraint("CK_PaymentClaim_Method", "\"Method\" IN ('BankTransfer', 'Card', 'Cash')");
                    table.CheckConstraint("CK_PaymentClaim_Status", "\"Status\" IN ('Submitted', 'Withdrawn', 'Approved', 'Rejected')");
                    table.ForeignKey(
                        name: "FK_PaymentClaim_StoredFile_ReceiptFileId",
                        column: x => x.ReceiptFileId,
                        principalSchema: "Files",
                        principalTable: "StoredFile",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentClaim_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentClaim_Tenure_TenantId_TenureId",
                        columns: x => new { x.TenantId, x.TenureId },
                        principalSchema: "People",
                        principalTable: "Tenure",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ClaimedDebt",
                schema: "Payments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    ClaimId = table.Column<long>(type: "bigint", nullable: false),
                    ChargeId = table.Column<long>(type: "bigint", nullable: true),
                    OpeningDebtId = table.Column<long>(type: "bigint", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: true),
                    ModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClaimedDebt", x => x.Id);
                    table.UniqueConstraint("AK_ClaimedDebt_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_ClaimedDebt_One", "(\"ChargeId\" IS NULL AND \"OpeningDebtId\" IS NOT NULL) OR (\"ChargeId\" IS NOT NULL AND \"OpeningDebtId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_ClaimedDebt_ChargeBatch_TenantId_ChargeId",
                        columns: x => new { x.TenantId, x.ChargeId },
                        principalSchema: "Charges",
                        principalTable: "ChargeBatch",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ClaimedDebt_Obligation_TenantId_OpeningDebtId",
                        columns: x => new { x.TenantId, x.OpeningDebtId },
                        principalSchema: "Charges",
                        principalTable: "Obligation",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ClaimedDebt_PaymentClaim_TenantId_ClaimId",
                        columns: x => new { x.TenantId, x.ClaimId },
                        principalSchema: "Payments",
                        principalTable: "PaymentClaim",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ClaimedDebt_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ClaimReview",
                schema: "Payments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    ClaimId = table.Column<long>(type: "bigint", nullable: false),
                    Action = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ApprovedAmount = table.Column<long>(type: "bigint", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ByUserId = table.Column<long>(type: "bigint", nullable: false),
                    IsOwn = table.Column<bool>(type: "boolean", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: true),
                    ModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClaimReview", x => x.Id);
                    table.UniqueConstraint("AK_ClaimReview_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_ClaimReview_Action", "\"Action\" IN ('Approved', 'Rejected', 'Withdrawn')");
                    table.CheckConstraint("CK_ClaimReview_ApprovedAmount", "(\"Action\" = 'Approved' AND \"ApprovedAmount\" IS NOT NULL AND \"ApprovedAmount\" > 0) OR (\"Action\" <> 'Approved' AND \"ApprovedAmount\" IS NULL)");
                    table.CheckConstraint("CK_ClaimReview_Reason", "\"Action\" <> 'Rejected' OR \"Reason\" IS NOT NULL");
                    table.ForeignKey(
                        name: "FK_ClaimReview_PaymentClaim_TenantId_ClaimId",
                        columns: x => new { x.TenantId, x.ClaimId },
                        principalSchema: "Payments",
                        principalTable: "PaymentClaim",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ClaimReview_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Payment_ClaimId",
                schema: "Payments",
                table: "Payment",
                columns: new[] { "TenantId", "ClaimId" },
                unique: true,
                filter: "\"ClaimId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ClaimedDebt_TenantId_ChargeId",
                schema: "Payments",
                table: "ClaimedDebt",
                columns: new[] { "TenantId", "ChargeId" });

            migrationBuilder.CreateIndex(
                name: "IX_ClaimedDebt_TenantId_ClaimId",
                schema: "Payments",
                table: "ClaimedDebt",
                columns: new[] { "TenantId", "ClaimId" });

            migrationBuilder.CreateIndex(
                name: "IX_ClaimedDebt_TenantId_OpeningDebtId",
                schema: "Payments",
                table: "ClaimedDebt",
                columns: new[] { "TenantId", "OpeningDebtId" });

            migrationBuilder.CreateIndex(
                name: "IX_ClaimReview_ClaimId",
                schema: "Payments",
                table: "ClaimReview",
                columns: new[] { "TenantId", "ClaimId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentClaim_ReceiptFileId",
                schema: "Payments",
                table: "PaymentClaim",
                column: "ReceiptFileId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentClaim_TenantId_Status",
                schema: "Payments",
                table: "PaymentClaim",
                columns: new[] { "TenantId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentClaim_TenantId_TenureId",
                schema: "Payments",
                table: "PaymentClaim",
                columns: new[] { "TenantId", "TenureId" });

            migrationBuilder.AddForeignKey(
                name: "FK_Payment_PaymentClaim_TenantId_ClaimId",
                schema: "Payments",
                table: "Payment",
                columns: new[] { "TenantId", "ClaimId" },
                principalSchema: "Payments",
                principalTable: "PaymentClaim",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql(ClaimsSql.Up);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Payment_PaymentClaim_TenantId_ClaimId",
                schema: "Payments",
                table: "Payment");

            migrationBuilder.DropTable(
                name: "ClaimedDebt",
                schema: "Payments");

            migrationBuilder.DropTable(
                name: "ClaimReview",
                schema: "Payments");

            migrationBuilder.DropTable(
                name: "PaymentClaim",
                schema: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Payment_ClaimId",
                schema: "Payments",
                table: "Payment");

            migrationBuilder.DropColumn(
                name: "ClaimId",
                schema: "Payments",
                table: "Payment");

            migrationBuilder.Sql(ClaimsSql.Down);
        }
    }
}
