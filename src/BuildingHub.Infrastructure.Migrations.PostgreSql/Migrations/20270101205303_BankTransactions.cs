using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class BankTransactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "BankImport");

            migrationBuilder.CreateTable(
                name: "BankStatementImport",
                schema: "BankImport",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    MoneyAccountId = table.Column<long>(type: "bigint", nullable: false),
                    FirstDate = table.Column<DateOnly>(type: "date", nullable: false),
                    LastDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Added = table.Column<int>(type: "integer", nullable: false),
                    Completed = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: true),
                    ModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankStatementImport", x => x.Id);
                    table.UniqueConstraint("AK_BankStatementImport_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_BankStatementImport_Dates", "\"LastDate\" >= \"FirstDate\"");
                    table.ForeignKey(
                        name: "FK_BankStatementImport_MoneyAccount_TenantId_MoneyAccountId",
                        columns: x => new { x.TenantId, x.MoneyAccountId },
                        principalSchema: "Treasury",
                        principalTable: "MoneyAccount",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BankStatementImport_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BankTransaction",
                schema: "BankImport",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    MoneyAccountId = table.Column<long>(type: "bigint", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Time = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    Second = table.Column<int>(type: "integer", nullable: true),
                    Direction = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    Balance = table.Column<long>(type: "bigint", nullable: false),
                    Source = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Counterparty = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CounterpartyKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SerialNumber = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    DepositId = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    StatementImportId = table.Column<long>(type: "bigint", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: true),
                    ModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankTransaction", x => x.Id);
                    table.UniqueConstraint("AK_BankTransaction_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_BankTransaction_Amount", "\"Amount\" > 0");
                    table.CheckConstraint("CK_BankTransaction_Direction", "\"Direction\" IN ('Deposit', 'Withdrawal')");
                    table.CheckConstraint("CK_BankTransaction_Import", "\"Source\" <> 'Statement' OR \"StatementImportId\" IS NOT NULL");
                    table.CheckConstraint("CK_BankTransaction_Second", "\"Second\" IS NULL OR (\"Second\" >= 0 AND \"Second\" <= 59)");
                    table.CheckConstraint("CK_BankTransaction_Source", "\"Source\" IN ('Message', 'Statement', 'Manual')");
                    table.ForeignKey(
                        name: "FK_BankTransaction_BankStatementImport_TenantId_StatementImpor~",
                        columns: x => new { x.TenantId, x.StatementImportId },
                        principalSchema: "BankImport",
                        principalTable: "BankStatementImport",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BankTransaction_MoneyAccount_TenantId_MoneyAccountId",
                        columns: x => new { x.TenantId, x.MoneyAccountId },
                        principalSchema: "Treasury",
                        principalTable: "MoneyAccount",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BankTransaction_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BankStatementImport_TenantId_MoneyAccountId",
                schema: "BankImport",
                table: "BankStatementImport",
                columns: new[] { "TenantId", "MoneyAccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_BankTransaction_Same",
                schema: "BankImport",
                table: "BankTransaction",
                columns: new[] { "TenantId", "MoneyAccountId", "Date", "Time", "Direction", "Amount", "Balance" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BankTransaction_TenantId_CounterpartyKey_Date",
                schema: "BankImport",
                table: "BankTransaction",
                columns: new[] { "TenantId", "CounterpartyKey", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_BankTransaction_TenantId_StatementImportId",
                schema: "BankImport",
                table: "BankTransaction",
                columns: new[] { "TenantId", "StatementImportId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BankTransaction",
                schema: "BankImport");

            migrationBuilder.DropTable(
                name: "BankStatementImport",
                schema: "BankImport");
        }
    }
}
