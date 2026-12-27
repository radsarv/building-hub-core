using BuildingHub.Infrastructure.Persistence;

namespace BuildingHub.Infrastructure.Migrations.SqlServer.Migrations;

/// <summary>Hand-written SQL of the PaymentClaims migration (DBC-01), the SQL Server form of the PostgreSQL migration's.</summary>
internal static class ClaimsSql
{
    /// <summary>Runs last, and goes with its table on the way down. How a claim ended never changes (R-0010 FR-6).</summary>
    public static string Up => $"""
        CREATE TRIGGER "Payments"."{SqlServerSafetyNets.ClaimReviewNoChangeTrigger}" ON "Payments"."ClaimReview"
        AFTER UPDATE, DELETE AS
        BEGIN
            SET NOCOUNT ON;
            IF NOT EXISTS (SELECT 1 FROM deleted) RETURN;
            THROW {SqlServerSafetyNets.AppendOnlyError}, N'Claim reviews never change.', 1;
        END
        """;
}
