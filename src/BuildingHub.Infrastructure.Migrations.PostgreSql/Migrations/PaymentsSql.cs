namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations;

/// <summary>Hand-written SQL of the Payments migration (DBC-01).</summary>
internal static class PaymentsSql
{
    /// <summary>Runs last.</summary>
    public const string Up = """
        -- What a payment paid never changes; a wrong payment is reversed (R-0010 FR-8).
        CREATE FUNCTION "Payments"."RefuseAllocationChange"() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'Payment allocations never change.' USING ERRCODE = 'restrict_violation';
        END
        $$;
        CREATE TRIGGER "TR_PaymentAllocation_NoChange" BEFORE UPDATE OR DELETE OR TRUNCATE ON "Payments"."PaymentAllocation"
            FOR EACH STATEMENT EXECUTE FUNCTION "Payments"."RefuseAllocationChange"();
        """;

    /// <summary>Runs last on the way down: the trigger goes with its table, the function stays behind.</summary>
    public const string Down = """DROP FUNCTION "Payments"."RefuseAllocationChange"();""";
}
