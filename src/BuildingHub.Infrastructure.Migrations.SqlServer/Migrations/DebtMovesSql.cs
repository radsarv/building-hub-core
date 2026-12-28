using BuildingHub.Infrastructure.Persistence;

namespace BuildingHub.Infrastructure.Migrations.SqlServer.Migrations;

/// <summary>Hand-written SQL of the DebtMoves migration (DBC-01), the SQL Server form of the PostgreSQL migration's.</summary>
internal static class DebtMovesSql
{
    /// <summary>Runs last; the trigger goes with its table on the way down.</summary>
    public static string Up => $"""
        -- What was moved or offered never changes; a wrong move is reversed (R-0011 FR-8).
        CREATE TRIGGER "Payments"."{SqlServerSafetyNets.DebtMovePartNoChangeTrigger}" ON "Payments"."DebtMovePart"
        AFTER UPDATE, DELETE AS
        BEGIN
            SET NOCOUNT ON;
            IF NOT EXISTS (SELECT 1 FROM deleted) RETURN;
            THROW {SqlServerSafetyNets.AppendOnlyError}, N'Parts of a move never change.', 1;
        END
        """;
}
