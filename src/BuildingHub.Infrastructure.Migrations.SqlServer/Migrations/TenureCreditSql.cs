using BuildingHub.Infrastructure.Persistence;

namespace BuildingHub.Infrastructure.Migrations.SqlServer.Migrations;

/// <summary>Hand-written SQL of the TenureCredit migration (DBC-01), the SQL Server form of the PostgreSQL migration's.</summary>
internal static class TenureCreditSql
{
    /// <summary>Runs last, and goes with its table on the way down. What credit paid never changes; a wrong use is reversed
    /// (R-0011 FR-3).</summary>
    public static string Up => $"""
        CREATE TRIGGER "Payments"."{SqlServerSafetyNets.CreditApplicationPartNoChangeTrigger}" ON "Payments"."CreditApplicationPart"
        AFTER UPDATE, DELETE AS
        BEGIN
            SET NOCOUNT ON;
            IF NOT EXISTS (SELECT 1 FROM deleted) RETURN;
            THROW {SqlServerSafetyNets.AppendOnlyError}, N'Parts of a credit application never change.', 1;
        END
        """;
}
