namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations;

/// <summary>Hand-written SQL of the TenureCredit migration (DBC-01).</summary>
internal static class TenureCreditSql
{
    /// <summary>Runs last.</summary>
    public const string Up = """
        -- What credit paid never changes; a wrong use is reversed (R-0011 FR-3).
        CREATE FUNCTION "Payments"."RefuseCreditPartChange"() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'Parts of a credit application never change.' USING ERRCODE = 'restrict_violation';
        END
        $$;
        CREATE TRIGGER "TR_CreditApplicationPart_NoChange" BEFORE UPDATE OR DELETE OR TRUNCATE ON "Payments"."CreditApplicationPart"
            FOR EACH STATEMENT EXECUTE FUNCTION "Payments"."RefuseCreditPartChange"();
        """;

    /// <summary>Runs last on the way down: the trigger goes with its table, the function stays behind.</summary>
    public const string Down = """DROP FUNCTION "Payments"."RefuseCreditPartChange"();""";
}
