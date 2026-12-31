using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class StatementBatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "StatementBatch",
                schema: "Files",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    BlockName = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    OnlyOwing = table.Column<bool>(type: "boolean", nullable: false),
                    AsOf = table.Column<DateOnly>(type: "date", nullable: false),
                    State = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Total = table.Column<int>(type: "integer", nullable: false),
                    RequestedByUserId = table.Column<long>(type: "bigint", nullable: false),
                    RequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    KeptUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FilesDeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PdfKey = table.Column<string>(type: "character(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    PdfSize = table.Column<long>(type: "bigint", nullable: true),
                    PicturesSize = table.Column<long>(type: "bigint", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: true),
                    ModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StatementBatch", x => x.Id);
                    table.UniqueConstraint("AK_StatementBatch_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_StatementBatch_Ended", "(\"State\" = 'Running' AND \"EndedAt\" IS NULL AND \"KeptUntil\" IS NULL) OR (\"State\" <> 'Running' AND \"EndedAt\" IS NOT NULL AND \"KeptUntil\" IS NOT NULL)");
                    table.CheckConstraint("CK_StatementBatch_Ready", "(\"State\" = 'Ready' AND \"PdfSize\" IS NOT NULL AND \"PicturesSize\" IS NOT NULL) OR (\"State\" <> 'Ready' AND \"PdfSize\" IS NULL AND \"PicturesSize\" IS NULL)");
                    table.CheckConstraint("CK_StatementBatch_State", "\"State\" IN ('Running', 'Ready', 'Stopped', 'Failed')");
                    table.CheckConstraint("CK_StatementBatch_Total", "\"Total\" > 0");
                    table.ForeignKey(
                        name: "FK_StatementBatch_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StatementBatch_UserAccount_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalSchema: "Access",
                        principalTable: "UserAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StatementBatchItem",
                schema: "Files",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    BatchId = table.Column<long>(type: "bigint", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    TenureId = table.Column<long>(type: "bigint", nullable: false),
                    FileName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PictureKey = table.Column<string>(type: "character(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    PictureSize = table.Column<long>(type: "bigint", nullable: true),
                    Document = table.Column<string>(type: "text", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: true),
                    ModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StatementBatchItem", x => x.Id);
                    table.UniqueConstraint("AK_StatementBatchItem_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_StatementBatchItem_Made", "(\"PictureSize\" IS NOT NULL AND \"PictureSize\" > 0) OR (\"PictureSize\" IS NULL AND \"Document\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_StatementBatchItem_StatementBatch_TenantId_BatchId",
                        columns: x => new { x.TenantId, x.BatchId },
                        principalSchema: "Files",
                        principalTable: "StatementBatch",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StatementBatchItem_Tenant_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "Tenancy",
                        principalTable: "Tenant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StatementBatchItem_Tenure_TenantId_TenureId",
                        columns: x => new { x.TenantId, x.TenureId },
                        principalSchema: "People",
                        principalTable: "Tenure",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StatementBatch_KeptUntil",
                schema: "Files",
                table: "StatementBatch",
                column: "KeptUntil",
                filter: "\"FilesDeletedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_StatementBatch_RequestedByUserId",
                schema: "Files",
                table: "StatementBatch",
                column: "RequestedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StatementBatch_Running",
                schema: "Files",
                table: "StatementBatch",
                column: "TenantId",
                unique: true,
                filter: "\"State\" = 'Running'");

            migrationBuilder.CreateIndex(
                name: "IX_StatementBatchItem_Position",
                schema: "Files",
                table: "StatementBatchItem",
                columns: new[] { "TenantId", "BatchId", "Position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StatementBatchItem_TenantId_TenureId",
                schema: "Files",
                table: "StatementBatchItem",
                columns: new[] { "TenantId", "TenureId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StatementBatchItem",
                schema: "Files");

            migrationBuilder.DropTable(
                name: "StatementBatch",
                schema: "Files");
        }
    }
}
