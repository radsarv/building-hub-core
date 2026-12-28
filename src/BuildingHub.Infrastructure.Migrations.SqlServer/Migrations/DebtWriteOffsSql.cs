using BuildingHub.Infrastructure.Persistence;

namespace BuildingHub.Infrastructure.Migrations.SqlServer.Migrations;

/// <summary>Hand-written SQL of the DebtWriteOffs migration (DBC-01), the SQL Server form of the PostgreSQL migration's.</summary>
internal static class DebtWriteOffsSql
{
    /// <summary>Runs last; the triggers go with their tables on the way down.</summary>
    public static string Up => $"""
        -- What was written off never changes; a wrong write-off is reversed (R-0011 FR-7).
        CREATE TRIGGER "Payments"."{SqlServerSafetyNets.WriteOffPartNoChangeTrigger}" ON "Payments"."WriteOffPart"
        AFTER UPDATE, DELETE AS
        BEGIN
            SET NOCOUNT ON;
            IF NOT EXISTS (SELECT 1 FROM deleted) RETURN;
            THROW {SqlServerSafetyNets.AppendOnlyError}, N'Parts of a write-off never change.', 1;
        END
        GO

        -- Every deactivation of a debt and its end are kept (R-0011 FR-10).
        CREATE TRIGGER "Payments"."{SqlServerSafetyNets.DebtStatusChangeNoChangeTrigger}" ON "Payments"."DebtStatusChange"
        AFTER UPDATE, DELETE AS
        BEGIN
            SET NOCOUNT ON;
            IF NOT EXISTS (SELECT 1 FROM deleted) RETURN;
            THROW {SqlServerSafetyNets.AppendOnlyError}, N'The history of a debt never changes.', 1;
        END
        """;
}
