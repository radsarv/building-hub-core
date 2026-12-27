using BuildingHub.Infrastructure.Persistence;

namespace BuildingHub.Infrastructure.Migrations.SqlServer.Migrations;

/// <summary>Hand-written SQL of the Payments migration (DBC-01), the SQL Server form of the PostgreSQL migration's.</summary>
internal static class PaymentsSql
{
    /// <summary>Runs last, and goes with its table on the way down. What a payment paid never changes; a wrong payment is
    /// reversed (R-0010 FR-8).</summary>
    public static string Up => $"""
        CREATE TRIGGER "Payments"."{SqlServerSafetyNets.PaymentAllocationNoChangeTrigger}" ON "Payments"."PaymentAllocation"
        AFTER UPDATE, DELETE AS
        BEGIN
            SET NOCOUNT ON;
            IF NOT EXISTS (SELECT 1 FROM deleted) RETURN;
            THROW {SqlServerSafetyNets.AppendOnlyError}, N'Payment allocations never change.', 1;
        END
        """;
}
