namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations;

/// <summary>Hand-written SQL of the PaymentClaims migration (DBC-01).</summary>
internal static class ClaimsSql
{
    /// <summary>Runs last.</summary>
    public const string Up = """
        -- How a claim ended never changes (R-0010 FR-6).
        CREATE FUNCTION "Payments"."RefuseReviewChange"() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'Claim reviews never change.' USING ERRCODE = 'restrict_violation';
        END
        $$;
        CREATE TRIGGER "TR_ClaimReview_NoChange" BEFORE UPDATE OR DELETE OR TRUNCATE ON "Payments"."ClaimReview"
            FOR EACH STATEMENT EXECUTE FUNCTION "Payments"."RefuseReviewChange"();
        """;

    /// <summary>Runs last on the way down: the trigger goes with its table, the function stays behind.</summary>
    public const string Down = """DROP FUNCTION "Payments"."RefuseReviewChange"();""";
}
